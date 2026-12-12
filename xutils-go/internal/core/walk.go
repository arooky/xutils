package core

import (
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
	// Progress 可为 nil；启用时由 cli 注入，每处理完一个条目后回调累计值（文档 §5.10）。
	// 签名：func(files, dirs, bytes int64)——传入的是从遍历开始到当前的累计值。
	Progress func(files, dirs, bytes int64)
}

// walkState 是遍历递归中共享的可变状态（非 WalkOptions 的纯输入参数）。
// 由 StatPath 初始化，通过指针传递给 accumulate 递归。
type walkState struct {
	mu           sync.Mutex // 保护计数、max-visited、进度累计；Jobs>1 时 worker 并发写
	topPath      string     // 顶层路径（用于计算 exclude 的相对路径）
	rootDevice   string     // 根设备标识（OneFileSystem 启用时非空）
	visitedCount int        // --max-visited 累计进入的目录数（含顶层；仅 follow 模式下递增，C1）
	// maxVisitedSkipped 是 --max-visited 超限被跳过的目录总数（S10）：首次超限记 WalkError，
	// 后续超限只累加此计数，遍历结束后由 StatPath 追加一条聚合错误，避免宽目录下海量重复。
	maxVisitedSkipped int
	// maxVisitedReported 标记是否已追加首次超限 WalkError（S10：确保逐条错误只报一次）。
	maxVisitedReported bool
	files              int64 // 进度：累计已处理文件数
	dirs               int64 // 进度：累计已处理目录数
	bytes              int64 // 进度：累计已处理字节数
	jobs               int   // 归一后的并行度（至少 1）
	// tokens 是额外 worker 令牌（容量 jobs-1）。当前 goroutine 占用第 1 个名额，
	// 子目录仅在 tryWorker 成功时另起 goroutine，避免持锁等待子任务死锁。
	tokens  chan struct{}
	ranking *topFilesCollector // 本顶层唯一榜单，串行/并行共用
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
		f, oerr := os.Open(path)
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
		rep := newReport(path, TypeDir, 0, 0, 0, 1) // 目录自身计入 dirs=1
		entries, rerr := os.ReadDir(path)
		if rerr != nil {
			// 顶层目录不可读 → 顶层失败（退出码 5），而非深层跳过（文档 §3）。
			return nil, classifyTopError(path, rerr)
		}
		// visited 是「当前 DFS 祖先链」集合（随递归 push/pop），而非整棵子树共享的全局累积集合：
		// 仅当跟随到的目录目标是「根到当前节点路径上的祖先」时才判为环（会无限递归，文档 §5.3）。
		// 兄弟链接/DAG 汇聚到同一目标不是环，应照常下钻并重复计数（v0.1 明确不去重，文档 §5.4）。
		// 这里把顶层目录自身作为祖先链的栈底压入，其在整个 accumulate 期间保持为祖先。
		visited := map[dirKey]struct{}{}
		if opts.Follow {
			if id, ok := dirID(path); ok {
				visited[id] = struct{}{}
			}
		}

		// 初始化遍历共享状态。
		st := &walkState{topPath: path, ranking: ranking}
		st.jobs = opts.Jobs
		if st.jobs < 1 {
			st.jobs = 1
		}
		if st.jobs > 1 {
			// 当前 goroutine 占用 1 个名额，其余 jobs-1 个令牌供兄弟子目录抢。
			st.tokens = make(chan struct{}, st.jobs-1)
			for i := 0; i < st.jobs-1; i++ {
				st.tokens <- struct{}{}
			}
		}
		st.dirs = 1 // 顶层目录自身
		if opts.Follow {
			// C1：根目录计为第 1 个 visited（消除 off-by-one）。--max-visited 度量的是
			// "累计进入的唯一目录数（含顶层）"，而非回溯时递减的祖先链集合大小（文档 §5.9）。
			st.visitedCount = 1
		}
		if opts.OneFileSystem {
			dev, derr := deviceID(path)
			if derr == nil {
				st.rootDevice = dev
			}
			// 取不到设备标识时 rootDevice 为空，后续检查会跳过（宽容降级）。
		}

		steps := accumulate(rep, path, entries, 0, opts, visited, st)
		// 并行且开启硬链接去重时，体积归属按 ReadDir DFS 序在遍历结束后登记（文档 §5.4）。
		if len(steps) > 0 {
			settleHardlinks(rep, steps, &opts, st)
		}
		// S10：遍历结束后，若首次超限之外还有被跳过的目录，追加一条聚合错误（只报一次），
		// 避免宽目录下成千上万条重复的 max_visited_exceeded。
		if st.maxVisitedSkipped > 1 {
			rep.Errors = append(rep.Errors, WalkError{
				Path:    path,
				Code:    CodeMaxVisitedExceeded,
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

// accumulate 递归累加 dirPath 下 entries 的字节/文件/目录数到 rep，并按 MaxDepth 展开 children。
// curDepth 是 dirPath 相对顶层的深度（顶层为 0）。深层出错只收集进 rep.Errors 并继续（文档 §3）。
func accumulate(rep *SizeReport, dirPath string, entries []fs.DirEntry, curDepth int, opts WalkOptions, visited map[dirKey]struct{}, st *walkState) []visitStep {
	if st != nil && st.jobs > 1 {
		return accumulateParallel(rep, dirPath, entries, curDepth, opts, visited, st)
	}
	accumulateSerial(rep, dirPath, entries, curDepth, opts, visited, st)
	return nil
}

// accumulateSerial 是 v0.5 串行 DFS（--jobs 1 / 缺省），保持 ReadDir 序与既有测试字节级兼容。
func accumulateSerial(rep *SizeReport, dirPath string, entries []fs.DirEntry, curDepth int, opts WalkOptions, visited map[dirKey]struct{}, st *walkState) {
	for _, e := range entries {
		childPath := entryPath(dirPath, e.Name())

		// --exclude：计算相对顶层路径，对 pattern 做 glob 匹配（文档 §5.7）。
		// 同时匹配相对路径和裸文件名，任一命中则跳过（不下钻不计数）。
		if len(opts.ExcludePatterns) > 0 {
			relPath, rerr := filepath.Rel(st.topPath, childPath)
			if rerr != nil {
				relPath = childPath // S7：Rel 失败（如跨卷）时退回完整路径，仍参与 glob 匹配
			}
			if matchExclude(relPath, e.Name(), opts.ExcludePatterns) {
				opts.trace("排除 %s（匹配排除模式）", childPath)
				continue
			}
		}

		info, ierr := e.Info() // Lstat 语义，不跟随链接
		if ierr != nil {
			// #10：-vv 下记录被跳过的条目及原始错误（原始 Win32 op/英文系统消息进 trace，
			// errors[].message 只保留归一中文短语，见 deepError / #17）。
			opts.trace("跳过条目（读取元数据失败：%v）：%s", ierr, childPath)
			rep.Errors = append(rep.Errors, deepError(childPath, ierr))
			continue
		}

		link := isLink(info, childPath)
		if link && !opts.Follow {
			// 默认不跟随：只计链接自身字节/占用，不进入目标、不计入 files/dirs（文档 §5.3）。
			n := info.Size()
			rep.Bytes += n
			rep.AllocatedBytes += linkAllocatedSize(childPath, info)
			st.bytes += n
			opts.trace("跳过符号链接（不跟随）：%s", childPath)
			opts.progress(st)
			continue
		}

		// 跟随链接时解析目标信息（os.Stat 跟随）。
		targetInfo := info
		if link && opts.Follow {
			ti, terr := os.Stat(childPath)
			if terr != nil {
				// #10：-vv 下记录跟随链接时 os.Stat 失败的跳过路径与原始错误。
				opts.trace("跳过链接（跟随解析目标失败：%v）：%s", terr, childPath)
				rep.Errors = append(rep.Errors, deepError(childPath, terr))
				continue
			}
			targetInfo = ti
		}

		switch {
		case targetInfo.IsDir():
			if opts.PrivateDir != nil && opts.PrivateDir(targetInfo) {
				continue
			}
			// -x/--one-file-system：进入子目录前检查设备边界（文档 §5.8）。
			// 只对目录检查（文件的设备与父目录相同），不匹配则跳过。
			if opts.OneFileSystem && st.rootDevice != "" {
				childDev, derr := deviceID(childPath)
				if derr == nil && childDev != st.rootDevice {
					opts.trace("跳过跨设备目录: %s, devID=%s", childPath, childDev)
					continue
				}
			}

			// --follow 环检测：进入子目录前把其解析标识 push 进祖先链 visited，
			// 回溯离开时 pop（见下方两处 delete）。判环只与「当前栈中的祖先标识」比较，
			// 而非与全局累积集合比较——这是修复兄弟链接被误报 symlink_loop 的关键（文档 §5.3）。
			var pushedKey dirKey
			pushed := false
			if opts.Follow {
				id, ok := dirID(childPath)
				if ok {
					if _, seen := visited[id]; seen {
						// 目标已是当前路径的祖先 → 真环（继续下钻会无限递归），跳过并计入 errors。
						opts.trace("检测到符号链接环（目标为祖先目录），跳过：%s", childPath)
						rep.Errors = append(rep.Errors, WalkError{
							Path:    childPath,
							Code:    CodeSymlinkLoop,
							Message: "跟随符号链接时检测到环（目标为当前路径祖先）",
						})
						continue
					}
				}

				// --max-visited 护栏（文档 §5.9）：仅 follow 模式下，每次进入子目录递增计数。
				// S9：计数移出 `if ok` 分支——即便 dirID 取不到也计数，度量的是"累计进入的目录数"。
				if opts.MaxVisited > 0 {
					st.visitedCount++
					if st.visitedCount > opts.MaxVisited {
						opts.trace("--max-visited %d 已达上限，跳过 %s（累计访问 %d 个目录）", opts.MaxVisited, childPath, st.visitedCount)
						st.maxVisitedSkipped++
						// S10：只在首次超限追加 WalkError（cli 据此写一次 stderr 警告），后续超限仅累加计数，
						// 遍历结束后由 StatPath 追加一条聚合错误，避免宽目录下成千上万条重复。
						if !st.maxVisitedReported {
							st.maxVisitedReported = true
							rep.Errors = append(rep.Errors, WalkError{
								Path:    childPath,
								Code:    CodeMaxVisitedExceeded,
								Message: fmt.Sprintf("--max-visited %d 已达上限，累计访问 %d 个目录", opts.MaxVisited, st.visitedCount),
							})
						}
						continue
					}
				}

				if ok {
					visited[id] = struct{}{} // 进入子目录：push 到祖先链
					pushedKey = id
					pushed = true
				}
			}
			childEntries, cerr := os.ReadDir(childPath)
			if cerr != nil {
				if pushed {
					delete(visited, pushedKey) // 回溯：不可读也要 pop，避免污染兄弟分支
				}
				// 深层目录不可读 → 跳过 + 收集 errors，继续统计其余（退出码最终为 1，文档 §3）。
				rep.Errors = append(rep.Errors, deepError(childPath, cerr))
				rep.Dirs += 1 // 该目录存在但不可读，仍计入目录数
				st.dirs++
				opts.trace("跳过不可读目录：%s", childPath)
				opts.progress(st)
				continue
			}
			childRep := newReport(childPath, TypeDir, 0, 0, 0, 1)
			st.dirs++ // 进入可读子目录
			accumulate(childRep, childPath, childEntries, curDepth+1, opts, visited, st)
			if pushed {
				// 回溯：离开该子目录，pop 出祖先链，使其标识不再影响后续兄弟分支的判环。
				delete(visited, pushedKey)
			}
			rep.Bytes += childRep.Bytes
			rep.AllocatedBytes += childRep.AllocatedBytes
			rep.Files += childRep.Files
			rep.Dirs += childRep.Dirs
			rep.HardlinksDeduped += childRep.HardlinksDeduped
			// 深层错误统一上浮到顶层路径报告（扁平列表），随后清空子节点自身的 errors，
			// 避免 JSON 中同一跳过项在父与子重复出现（文档 §4.2：paths[].errors 收集跳过项）。
			// 这样即便 --max-depth=0（子节点不进 children）深层错误也不会丢失。
			rep.Errors = append(rep.Errors, childRep.Errors...)
			childRep.Errors = []WalkError{}
			if curDepth < opts.MaxDepth {
				rep.Children = append(rep.Children, childRep)
			}
			opts.progress(st)

		case targetInfo.Mode().IsRegular():
			// 普通文件：累加逻辑字节与磁盘占用；缺省硬链接不去重（文档 §5.4）。
			if skippedHardlink(childPath, targetInfo, &opts) {
				rep.HardlinksDeduped++
				rep.Files++
				st.files++
				opts.trace("跳过硬链接重复（已计过同一 inode）：%s", childPath)
				opts.progress(st)
				break
			}
			n := targetInfo.Size()
			allocated := allocatedSize(childPath, targetInfo)
			rep.Bytes += n
			rep.AllocatedBytes += allocated
			st.ranking.add(FileEntry{Path: childPath, Bytes: n, AllocatedBytes: allocated})
			rep.Files++
			st.files++
			st.bytes += n
			opts.progress(st)

		default:
			// 其它不规则文件（socket/fifo/设备等）：只计自身字节/占用，不计 files/dirs。
			n := targetInfo.Size()
			rep.Bytes += n
			rep.AllocatedBytes += allocatedSize(childPath, targetInfo)
			st.bytes += n
			opts.progress(st)
		}
	}

	// --sort：同一父目录下的子目录小计按 bytes 降序（稳定排序，文档 §2.2）。
	if opts.Sort {
		sort.SliceStable(rep.Children, func(i, j int) bool {
			return rep.Children[i].Bytes > rep.Children[j].Bytes
		})
	}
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

// progress 是 opts.Progress 的 nil 安全包装，传入 walkState 的累计值。
// Jobs>1 时并发写计数，先在锁内快照再回调，避免 data race。
func (o WalkOptions) progress(st *walkState) {
	if o.Progress == nil || st == nil {
		return
	}
	if st.jobs > 1 {
		st.mu.Lock()
		f, d, b := st.files, st.dirs, st.bytes
		st.mu.Unlock()
		o.Progress(f, d, b)
		return
	}
	o.Progress(st.files, st.dirs, st.bytes)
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
