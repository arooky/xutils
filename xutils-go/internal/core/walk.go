package core

import (
	"context"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
	"sync"
)

// dirKey 是目录的唯一标识类型，用于 --follow 时的环检测（文档 §5.3）。
// 具体构造由平台文件提供：Unix 用 dev+inode，Windows 用卷序列号+文件索引。
type dirKey string

// WalkOptions 是遍历的纯输入参数（不含任何 pflag / output 类型，保证 core 独立可测）。
type WalkOptions struct {
	// PrivateDir 是本次调用为清单暂存创建的目录，不计入用户路径。
	PrivateDir func(os.FileInfo) bool
	MaxDepth   int  // 0 = 仅输出顶层总数；>0 = 展开到第 N 层子目录并打小计（文档 §2.2）
	Sort       bool // 按 bytes 降序排列（文档 §2.2）
	Follow     bool // 跟随符号链接（默认 false，文档 §5.3）
	// ExcludePatterns 是 --exclude 指定的 glob 模式列表（文档 §5.7）。
	// 对每个条目，用 path.Match（分隔符先归一为 '/'）同时匹配「相对顶层路径」和「裸文件名」，任一命中则跳过。
	// 大小写一律 case-sensitive（跨平台一致）。
	ExcludePatterns []string
	// OneFileSystem 是 -x/--one-file-system 开关（文档 §5.8）。
	// 启用时，进入子目录前检查其设备标识是否与顶层路径相同，不同则跳过。
	OneFileSystem bool
	// MaxVisited 限制 -L 模式下累计进入的目录总数（含顶层；0 = 无限，文档 §5.9）。
	// 仅在 Follow=true 时生效；超限时跳过子树并追加 WalkError。
	MaxVisited int
	// Jobs 是 --jobs 并行度（文档 §5.11）。n≥1；0 或未设时按 1（串行，与 v0.5 兼容）。
	// 同一套累加算法的并发执行，不是换算法；children 仍按 ReadDir 序合并。
	Jobs     int
	TopFiles int    // 每个顶层的文件榜上限，0 禁用
	TopBy    string // bytes（默认）或 allocated；只影响文件榜
	// DedupeHardlinks 是 --dedupe-hardlinks 开关（文档 §5.4）。
	// 开启后同一 (dev,inode) / Windows (卷序列号, FileIndex) 的普通文件只计一次 apparent 与 allocated。
	DedupeHardlinks bool
	// SeenInodes 是去重已见表，一次调用内跨顶层路径共享（对齐 du）。
	// nil 且 DedupeHardlinks 时由 StatPath 自建；CLI 应预先分配以便多路径共享。
	SeenInodes map[string]struct{}
	// SeenMu 保护 SeenInodes。Jobs>1 时必须非 nil；CLI 跨顶层路径应传入同一把锁。
	// nil 且 DedupeHardlinks 时由 StatPath 自建（仅覆盖本次调用）。
	SeenMu *sync.Mutex
	// Trace 可为 nil；-vv 时由 cli 注入，记录符号链接处理决策到 stderr（文档 §2.1）。
	// 用回调而非直接依赖 output 包，保持 core 的纯函数边界（文档 §7.1）。
	Trace func(format string, args ...any)
	// Progress 可为 nil；启用时由 cli 注入，遍历期间回调已处理的累计值（文档 §5.10）。
	// 签名：func(files, dirs, bytes int64)——传入的是从遍历开始到当前的累计值。
	Progress func(files, dirs, bytes int64)
}

// 只有发起遍历的 goroutine 合并结果和维护祖先链。并行读取只访问配置和只读字段。
type walkState struct {
	ctx                             context.Context
	opts                            WalkOptions
	open                            func(string) (directoryReader, error)
	topPath, rootDevice             string
	visited                         map[dirKey]struct{}
	visitedCount, maxVisitedSkipped int
	files, dirs, bytes              int64
	jobs                            int
	workers                         chan struct{}
	ranking                         *topFilesCollector
}

// CheckTopPath 在遍历开始前校验单个顶层路径的存在性与可访问性（fail-fast，文档 §3）。
// 返回 nil 表示通过；否则返回带 machine code 的 *Error（not_found / permission_denied /
// invalid_input），由 cli 映射为退出码 4 / 5 / 3。
func CheckTopPath(path string, follow bool) *Error {
	if path == "" {
		return &Error{Code: CodeInvalidInput, Message: "路径参数为空字符串"}
	}
	info, linkPath, err := statTop(path, follow)
	if err != nil {
		return classifyTopError(path, err)
	}
	// 不跟随的符号链接：链接自身存在即视为可访问，不进入目标。
	if linkPath != "" {
		return nil
	}
	// 目录：尝试打开以确认可读（顶层目录不可读属"顶层路径无权限"→ 退出码 5，文档 §3）。
	if info.IsDir() {
		f, oerr := openDirectory(path)
		if oerr != nil {
			return classifyTopError(path, oerr)
		}
		_ = f.Close()
	}
	return nil
}

// StatPath 统计单个顶层路径，返回其 SizeReport（含递归 children 与深层 errors）。
// 顶层不存在/无权限属致命错误，返回 (nil, *Error)；深层子项失败只收集进 Errors 并继续。
func StatPath(path string, opts WalkOptions) (*SizeReport, *Error) {
	return StatPathContext(context.Background(), path, opts)
}

// StatPathContext 允许清单在单棵目录树内响应中断，返回前收齐已发起的读取。
func StatPathContext(ctx context.Context, path string, opts WalkOptions) (*SizeReport, *Error) {
	return statPath(ctx, path, opts, openDirectory)
}

func statPath(ctx context.Context, path string, opts WalkOptions, open func(string) (directoryReader, error)) (*SizeReport, *Error) {
	if err := ctx.Err(); err != nil {
		return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("遍历已取消：%v", err)}
	}
	ranking := newTopFilesCollector(opts.TopFiles, opts.TopBy)
	if opts.DedupeHardlinks && opts.SeenInodes == nil {
		opts.SeenInodes = map[string]struct{}{}
	}
	if opts.DedupeHardlinks && opts.SeenMu == nil {
		opts.SeenMu = &sync.Mutex{}
	}
	info, linkPath, err := statTop(path, opts.Follow)
	if err != nil {
		return nil, classifyTopError(path, err)
	}

	// 符号链接且不跟随：只报告链接自身（type=symlink，bytes 取链接自身大小，文档 §5.3）。
	if linkPath != "" {
		opts.trace("不跟随符号链接：%s", path)
		rep := newReport(path, TypeSymlink, info.Size(), linkAllocatedSize(linkPath, info), 0, 0)
		rep.TopFiles = ranking.report()
		finalize(rep)
		return rep, nil
	}

	if info.IsDir() {
		st := &walkState{
			ctx: ctx, opts: opts, open: open, topPath: path, ranking: ranking,
			jobs: max(1, min(opts.Jobs, maxDirectoryReaders)), dirs: 1,
		}
		if opts.Follow {
			st.visited = make(map[dirKey]struct{})
			if id, ok := dirID(path); ok {
				st.visited[id] = struct{}{}
			}
			st.visitedCount = 1
			// 准入要先于读取。有限预算只能按 DFS 顺序分给下一个目录。
			if opts.MaxVisited > 0 {
				st.jobs = 1
			}
		}
		if st.jobs > 1 {
			st.workers = make(chan struct{}, st.jobs-1)
		}
		if opts.OneFileSystem {
			if dev, err := deviceID(path); err == nil {
				st.rootDevice = dev
			}
		}

		root, err := st.readDirectory(path)
		if err == nil {
			st.accumulate(root, 0)
		}
		if cancel := ctx.Err(); cancel != nil {
			return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("遍历已取消：%v", cancel)}
		}
		if err != nil {
			return nil, classifyTopError(path, err)
		}
		rep := root.report
		if st.maxVisitedSkipped > 1 {
			rep.Errors = append(rep.Errors, WalkError{
				Path: path, Code: CodeMaxVisitedExceeded,
				Message: fmt.Sprintf("另有 %d 个目录因 --max-visited %d 超限被跳过", st.maxVisitedSkipped-1, opts.MaxVisited),
			})
		}
		rep.TopFiles = ranking.report()
		finalize(rep)
		return rep, nil
	}

	// 普通文件（及其它不规则文件）：逻辑字节 + 磁盘占用（文档 §5.2）。
	rep := newReport(path, TypeFile, info.Size(), allocatedSize(path, info), 1, 0)
	if info.Mode().IsRegular() && skippedHardlink(path, info, &opts) {
		rep.Bytes = 0
		rep.AllocatedBytes = 0
		rep.HardlinksDeduped = 1
		opts.trace("跳过硬链接重复（已计过同一 inode）：%s", path)
	}
	if info.Mode().IsRegular() && rep.HardlinksDeduped == 0 {
		ranking.add(FileEntry{Path: path, Bytes: rep.Bytes, AllocatedBytes: rep.AllocatedBytes})
	}
	rep.TopFiles = ranking.report()
	finalize(rep)
	return rep, nil
}

// Unix 逐段解析链接后的 ..，不能在打开子项前用 Join 折叠。
func entryPath(dir, name string) string {
	if filepath.Separator == '/' && (strings.Contains(dir, "/../") || strings.HasSuffix(dir, "/..")) {
		return strings.TrimSuffix(dir, "/") + "/" + name
	}
	return filepath.Join(dir, name)
}

// normSep 把路径分隔符统一为 '/'，确保 --exclude 的 glob 匹配跨平台一致（C2）。
// Windows 的 filepath.Rel 返回 '\' 分隔路径，而用户写的 pattern 可能用 '/'；
// 归一化后统一用 path.Match（而非平台相关的 filepath.Match）按 '/' 语义比较，
// 避免 Windows 上含 '/' 的模式因 '\' ≠ '/' 而静默失效。
func normSep(s string) string { return strings.ReplaceAll(s, `\`, "/") }

// matchExclude 对相对路径和裸文件名逐一匹配排除模式列表，任一命中返回 true（文档 §5.7）。
// 一律 case-sensitive（path.Match 在 Unix 和 Windows 上均区分大小写）。
// C2：relPath 与 pattern 都先归一分隔符为 '/'，再用 path.Match，保证跨平台一致。
func matchExclude(relPath, name string, patterns []string) bool {
	rel := normSep(relPath)
	for _, p := range patterns {
		pn := normSep(p)
		if matched, _ := path.Match(pn, rel); matched {
			return true
		}
		if matched, _ := path.Match(pn, name); matched {
			return true
		}
	}
	return false
}

// ValidateExcludePattern 预检单个 --exclude 模式的语法（文档 §5.7、W3）。
// 空模式或 glob 语法非法（path.ErrBadPattern）时返回错误，供 cli 映射为退出码 3（输入无效），
// 避免无效模式被 filepath/path.Match 的 _ 静默吞掉而与用户预期不符。
func ValidateExcludePattern(p string) error {
	if p == "" {
		return errors.New("--exclude 模式不能为空")
	}
	if _, err := path.Match(normSep(p), ""); err != nil {
		return fmt.Errorf("--exclude 模式语法无效: %s", p)
	}
	return nil
}

// SortReports 对多个顶层路径结果按 bytes 降序稳定排序（--sort，文档 §2.2）。
func SortReports(reports []*SizeReport) {
	sort.SliceStable(reports, func(i, j int) bool {
		return reports[i].Bytes > reports[j].Bytes
	})
}

// statTop 同时返回不跟随时用于查询链接本身的路径。报告始终使用原始拼写。
func statTop(path string, follow bool) (fs.FileInfo, string, error) {
	if follow {
		info, err := os.Stat(path)
		return info, "", err
	}

	// 尾分隔符可能让 Lstat 进入目标，或令 Windows 无法查询联接标记。
	// 只剥末尾分隔符，不能用 Clean 折叠中间的 “链接/..”，也不能把卷根变成卷相对路径。
	end := len(path)
	volume := len(filepath.VolumeName(path))
	for end > volume && os.IsPathSeparator(path[end-1]) {
		end--
	}
	if end > volume {
		candidate := filepath.FromSlash(path[:end])
		info, err := os.Lstat(candidate)
		if err == nil && isLink(info, candidate) {
			return info, candidate, nil
		}
		if end == len(path) {
			return info, "", err
		}
	}
	// 非链接保持系统原有语义，例如普通文件加尾斜杠不能悄悄变成文件输入。
	info, err := os.Lstat(path)
	return info, "", err
}

// isLink 判定 info（路径 path）是否为符号链接语义的项：Unix 符号链接、
// Windows 名字代理 reparse point（符号链接 / junction / mount point）。
//
// 需 path 是因为 Windows 侧要取真实 ReparseTag 才能区分名字代理与非代理（DEDUP/WOF/CLOUD/AF_UNIX），
// 后者本质是普通/特殊文件而非链接，不应被判为 symlink（固化决策 D9）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：Windows 的 junction 是 reparse point，
// 与 Unix symlink 语义不同；C# 用 FileSystemInfo.LinkTarget/Attributes.HasFlag(ReparsePoint) 判定，
// Go 侧用 mode 位加平台特定的名字代理判定（isNameSurrogateLink 由构建标签分派）。
func isLink(info fs.FileInfo, path string) bool {
	if info.Mode()&fs.ModeSymlink != 0 {
		return true
	}
	return isNameSurrogateLink(info, path)
}

// skippedHardlink 在 --dedupe-hardlinks 开启时，若 path 的 inode 已经计过体积则返回 true。
// 第一次见到该 inode（且 nlink>1）时登记已见表并返回 false。取不到标识则不去重（文档 §5.4）。
func skippedHardlink(path string, info fs.FileInfo, opts *WalkOptions) bool {
	if opts == nil || !opts.DedupeHardlinks {
		return false
	}
	if opts.SeenInodes == nil {
		opts.SeenInodes = map[string]struct{}{}
	}
	key, nlink, ok := fileID(path, info)
	if !ok {
		opts.trace("无法取 inode，硬链接不去重：%s", path)
		return false
	}
	return noteSeen(string(key), nlink, opts)
}

// noteSeen 在已见表中登记 inode。已见过返回 true（调用方不再计入体积）。
// nlink≤1 不入表。调用方须已确认 DedupeHardlinks 且 id 非空。
func noteSeen(id string, nlink uint64, opts *WalkOptions) bool {
	if opts.SeenInodes == nil {
		opts.SeenInodes = map[string]struct{}{}
	}
	if opts.SeenMu != nil {
		opts.SeenMu.Lock()
		defer opts.SeenMu.Unlock()
	}
	if _, seen := opts.SeenInodes[id]; seen {
		return true
	}
	if nlink > 1 {
		opts.SeenInodes[id] = struct{}{}
	}
	return false
}

// newReport 构造一个 children/errors 均非 nil（空切片）的 SizeReport，
// 保证 JSON 序列化输出 [] 而非 null（文档 §4.2「默认 []」）。
func newReport(path, typ string, bytes, allocated, files, dirs int64) *SizeReport {
	return &SizeReport{
		Path:           path,
		Type:           typ,
		Bytes:          bytes,
		AllocatedBytes: allocated,
		Files:          files,
		Dirs:           dirs,
		Children:       []*SizeReport{},
		Errors:         []WalkError{},
	}
}

// finalize 递归填充每个节点的 Human 字段（人类可读形式），双轨同源（文档 §4.2）。
// 在字节累加与排序全部完成后调用一次。
func finalize(rep *SizeReport) {
	rep.Human = FormatBytes(rep.Bytes)
	for _, c := range rep.Children {
		finalize(c)
	}
}

// trace 是 opts.Trace 的 nil 安全包装。
func (o WalkOptions) trace(format string, args ...any) {
	if o.Trace != nil {
		o.Trace(format, args...)
	}
}

// progress 只从合并方调用。工作线程不得将尚未成功读完的目录计入进度。
func (st *walkState) progress(files, dirs, bytes int64) {
	if st.opts.Progress != nil {
		st.files += files
		st.dirs += dirs
		st.bytes += bytes
		st.opts.Progress(st.files, st.dirs, st.bytes)
	}
}

// classifyErr 是统一的错误分类器（固化决策 D1）：顶层致命与深层子项共用同一口径，
// 消除修复前顶层兜底 not_found、深层兜底 permission_denied 的不一致。映射：
//   - 符号链接环（Unix syscall.ELOOP；Windows 名字代理环由 isTopSymlinkLoop 兜底） → symlink_loop
//   - fs.ErrNotExist      → not_found
//   - fs.ErrPermission    → permission_denied
//   - 其它 I/O 错误（EIO/ESTALE/ENAMETOOLONG/ENOTDIR 等） → io_error
func classifyErr(err error) string {
	switch {
	case isSymlinkLoopErr(err):
		return CodeSymlinkLoop
	case errors.Is(err, fs.ErrNotExist):
		return CodeNotFound
	case errors.Is(err, fs.ErrPermission):
		return CodePermissionDenied
	default:
		return CodeIOError
	}
}

// classifyTopError 把顶层路径的 stat/read 错误映射为致命 *Error（文档 §3、固化决策 D1）。
// 以统一分类器 classifyErr 定码；额外对「跟随链接时顶层自身成环」做兜底识别（item 4）：
// 若分类为 io_error 且 os.Lstat 成功、该项为链接（stat 跟随失败但 lstat 不跟随成功），
// 则显式归为 symlink_loop（退出码 1），不再误落 not_found。
func classifyTopError(path string, err error) *Error {
	code := classifyErr(err)
	if code == CodeIOError && isTopSymlinkLoop(path) {
		code = CodeSymlinkLoop
	}
	return &Error{Code: code, Message: topMessage(path, code, err)}
}

// isTopSymlinkLoop 判定顶层错误是否为「路径自身是符号链接环」（item 4）：
// os.Stat（跟随）失败但 os.Lstat（不跟随）成功、且该项为链接。跨平台启发式：
// Unix 的 ELOOP 已由 classifyErr 直接识别，本函数主要兜底 Windows 等未映射为 ELOOP 的情况。
// 仅在分类为 io_error（非 notexist/permission）时调用，避免把断链（目标不存在→not_found）误判为环。
func isTopSymlinkLoop(path string) bool {
	li, lerr := os.Lstat(path)
	if lerr != nil {
		return false
	}
	return isLink(li, path)
}

// topMessage 按分类码生成顶层致命错误的人类可读消息（写 stderr 与 envelope.error.message）。
func topMessage(path string, code string, err error) string {
	switch code {
	case CodePermissionDenied:
		return fmt.Sprintf("权限不足：%s（%v）", path, err)
	case CodeNotFound:
		return fmt.Sprintf("路径不存在：%s", path)
	case CodeSymlinkLoop:
		return fmt.Sprintf("符号链接环：%s（跟随目标成环，无法解析）", path)
	default: // CodeIOError 等：保留原始错误文本，便于诊断
		return fmt.Sprintf("无法访问路径：%s（%v）", path, err)
	}
}

// deepError 把深层子项错误映射为 WalkError（进入 result.paths[].errors，文档 §3/§4.2）。
// 码由统一分类器 classifyErr 决定（D1：顶层与深层同码）；message 归一为简洁中文短语（#17），
// 「已跳过/警告」等表述由 cli 层统一添加，避免与 cli 的「警告：跳过」重复；io_error 等未归类
// 错误保留原始错误文本，原始 Win32 op 名/英文系统消息则由 -vv trace 承载。
func deepError(path string, err error) WalkError {
	code := classifyErr(err)
	return WalkError{Path: path, Code: code, Message: deepMessage(code, err)}
}

// deepMessage 生成深层跳过项的归一中文短语（#17）。
func deepMessage(code string, err error) string {
	switch code {
	case CodeNotFound:
		return "目标不存在"
	case CodePermissionDenied:
		return "权限不足"
	case CodeSymlinkLoop:
		return "符号链接环"
	default: // CodeIOError 等：保留原始错误文本
		return err.Error()
	}
}
