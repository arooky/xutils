package core

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
)

// dirKey 是目录的唯一标识类型，用于 --follow 时的环检测（文档 §5.3）。
// 具体构造由平台文件提供：Unix 用 dev+inode，Windows 用卷序列号+文件索引。
type dirKey string

// WalkOptions 是遍历的纯输入参数（不含任何 pflag / output 类型，保证 core 独立可测）。
type WalkOptions struct {
	MaxDepth int  // 0 = 仅输出顶层总数；>0 = 展开到第 N 层子目录并打小计（文档 §2.2）
	Sort     bool // 按 bytes 降序排列（文档 §2.2）
	Follow   bool // 跟随符号链接（默认 false，文档 §5.3）
	// Trace 可为 nil；-vv 时由 cli 注入，记录符号链接处理决策到 stderr（文档 §2.1）。
	// 用回调而非直接依赖 output 包，保持 core 的纯函数边界（文档 §7.1）。
	Trace func(format string, args ...any)
}

// CheckTopPath 在遍历开始前校验单个顶层路径的存在性与可访问性（fail-fast，文档 §3）。
// 返回 nil 表示通过；否则返回带 machine code 的 *Error（not_found / permission_denied /
// invalid_input），由 cli 映射为退出码 4 / 5 / 3。
func CheckTopPath(path string, follow bool) *Error {
	if path == "" {
		return &Error{Code: CodeInvalidInput, Message: "路径参数为空字符串"}
	}
	info, err := statTop(path, follow)
	if err != nil {
		return classifyTopError(path, err)
	}
	// 不跟随的符号链接：链接自身存在即视为可访问，不进入目标。
	if isLink(info, path) && !follow {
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
	info, err := statTop(path, opts.Follow)
	if err != nil {
		return nil, classifyTopError(path, err)
	}

	// 符号链接且不跟随：只报告链接自身（type=symlink，bytes 取链接自身大小，文档 §5.3）。
	if isLink(info, path) && !opts.Follow {
		opts.trace("不跟随符号链接：%s", path)
		rep := newReport(path, TypeSymlink, info.Size(), 0, 0)
		finalize(rep)
		return rep, nil
	}

	if info.IsDir() {
		rep := newReport(path, TypeDir, 0, 0, 1) // 目录自身计入 dirs=1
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
		accumulate(rep, path, entries, 0, opts, visited)
		finalize(rep)
		return rep, nil
	}

	// 普通文件（及其它不规则文件）：直接取其逻辑字节数（apparent size，文档 §5.2）。
	rep := newReport(path, TypeFile, info.Size(), 1, 0)
	finalize(rep)
	return rep, nil
}

// accumulate 递归累加 dirPath 下 entries 的字节/文件/目录数到 rep，并按 MaxDepth 展开 children。
// curDepth 是 dirPath 相对顶层的深度（顶层为 0）。深层出错只收集进 rep.Errors 并继续（文档 §3）。
func accumulate(rep *SizeReport, dirPath string, entries []fs.DirEntry, curDepth int, opts WalkOptions, visited map[dirKey]struct{}) {
	for _, e := range entries {
		childPath := filepath.Join(dirPath, e.Name())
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
			// 默认不跟随：只计链接自身字节，不进入目标、不计入 files/dirs（文档 §5.3）。
			rep.Bytes += info.Size()
			opts.trace("跳过符号链接（不跟随）：%s", childPath)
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
			// --follow 环检测：进入子目录前把其解析标识 push 进祖先链 visited，
			// 回溯离开时 pop（见下方两处 delete）。判环只与「当前栈中的祖先标识」比较，
			// 而非与全局累积集合比较——这是修复兄弟链接被误报 symlink_loop 的关键（文档 §5.3）。
			var pushedKey dirKey
			pushed := false
			if opts.Follow {
				if id, ok := dirID(childPath); ok {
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
				opts.trace("跳过不可读目录：%s", childPath)
				continue
			}
			childRep := newReport(childPath, TypeDir, 0, 0, 1)
			accumulate(childRep, childPath, childEntries, curDepth+1, opts, visited)
			if pushed {
				// 回溯：离开该子目录，pop 出祖先链，使其标识不再影响后续兄弟分支的判环。
				delete(visited, pushedKey)
			}
			rep.Bytes += childRep.Bytes
			rep.Files += childRep.Files
			rep.Dirs += childRep.Dirs
			// 深层错误统一上浮到顶层路径报告（扁平列表），随后清空子节点自身的 errors，
			// 避免 JSON 中同一跳过项在父与子重复出现（文档 §4.2：paths[].errors 收集跳过项）。
			// 这样即便 --max-depth=0（子节点不进 children）深层错误也不会丢失。
			rep.Errors = append(rep.Errors, childRep.Errors...)
			childRep.Errors = []WalkError{}
			if curDepth < opts.MaxDepth {
				rep.Children = append(rep.Children, childRep)
			}

		case targetInfo.Mode().IsRegular():
			// 普通文件：累加逻辑字节（apparent size）；硬链接不去重，重复计数（文档 §5.4）。
			rep.Bytes += targetInfo.Size()
			rep.Files++

		default:
			// 其它不规则文件（socket/fifo/设备等）：只计自身字节，不计 files/dirs。
			rep.Bytes += targetInfo.Size()
		}
	}

	// --sort：同一父目录下的子目录小计按 bytes 降序（稳定排序，文档 §2.2）。
	if opts.Sort {
		sort.SliceStable(rep.Children, func(i, j int) bool {
			return rep.Children[i].Bytes > rep.Children[j].Bytes
		})
	}
}

// SortReports 对多个顶层路径结果按 bytes 降序稳定排序（--sort，文档 §2.2）。
func SortReports(reports []*SizeReport) {
	sort.SliceStable(reports, func(i, j int) bool {
		return reports[i].Bytes > reports[j].Bytes
	})
}

// statTop 按是否跟随选择 os.Stat（跟随）或 os.Lstat（不跟随，默认）。
func statTop(path string, follow bool) (fs.FileInfo, error) {
	if follow {
		return os.Stat(path)
	}
	return os.Lstat(path)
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

// newReport 构造一个 children/errors 均非 nil（空切片）的 SizeReport，
// 保证 JSON 序列化输出 [] 而非 null（文档 §4.2「默认 []」）。
func newReport(path, typ string, bytes, files, dirs int64) *SizeReport {
	return &SizeReport{
		Path:     path,
		Type:     typ,
		Bytes:    bytes,
		Files:    files,
		Dirs:     dirs,
		Children: []*SizeReport{},
		Errors:   []WalkError{},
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
