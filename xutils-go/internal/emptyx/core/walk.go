package core

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
)

// ParseRoots 规范化位置参数：0 个路径默认 "."；空/仅空白 → invalid_input。
func ParseRoots(args []string) ([]string, *Error) {
	if len(args) == 0 {
		return []string{"."}, nil
	}
	roots := make([]string, 0, len(args))
	for _, a := range args {
		if strings.TrimSpace(a) == "" {
			return nil, &Error{Code: CodeInvalidInput, Message: FormatInvalidPath(a)}
		}
		roots = append(roots, a)
	}
	return roots, nil
}

// 链接根带尾分隔符时，直接 Lstat 可能穿透链接。保留文件系统根、卷根及中间路径分量。
func linkProbePath(path string) string {
	if len(path) == 0 || !os.IsPathSeparator(path[len(path)-1]) {
		return path
	}
	limit := len(filepath.VolumeName(path)) + 1
	for len(path) > limit && os.IsPathSeparator(path[len(path)-1]) {
		path = path[:len(path)-1]
	}
	return path
}

func lstatNode(path string) (os.FileInfo, error) {
	probe := linkProbePath(path)
	info, err := os.Lstat(probe)
	if err == nil && probe != path && !isSkippedLink(info, probe) && !info.IsDir() {
		// 普通文件带尾分隔符仍按原始参数交由操作系统判定。
		return os.Lstat(path)
	}
	return info, err
}

// Scan 对顶层路径做只读遍历，列出零字节文件与空目录。kinds 在写入 items 时过滤。文件系统是 I/O。
func Scan(ctx context.Context, req ScanRequest) Outcome {
	return scan(ctx, req, openDirectory)
}

func scan(ctx context.Context, req ScanRequest, open func(string) (directory, error)) Outcome {
	if err := ctx.Err(); err != nil {
		return interruptOutcome()
	}

	for _, root := range req.Roots {
		if ctx.Err() != nil {
			return interruptOutcome()
		}
		if _, err := lstatNode(root); err != nil {
			return topLevelAccessError(root, err)
		}
	}

	report := NewReport(req.Roots, req.MaxDepth, req.Exclude, req.Follow)
	seen := map[string]string{}

	for _, root := range req.Roots {
		if err := ctx.Err(); err != nil {
			return interruptOutcome()
		}
		w := walker{
			ctx: ctx, root: root, req: req, report: report, seen: seen,
			ancestors: map[dirKey]struct{}{}, open: open,
		}
		if err := w.visit(root); err != nil {
			if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
				return interruptOutcome()
			}
			// 根目录访问失败不属于深层部分失败，也不泄露先前根的部分报告。
			return topLevelAccessError(root, err)
		}
	}

	slices.SortFunc(report.Items, func(a, b Item) int { return strings.Compare(a.Path, b.Path) })
	report.EmptyFiles = 0
	report.EmptyDirs = 0
	for _, it := range report.Items {
		if it.Kind == KindFile {
			report.EmptyFiles++
		} else {
			report.EmptyDirs++
		}
	}

	if len(report.Errors) > 0 {
		return Outcome{
			ExitCode: ExitPartial,
			Report:   report,
			Err: &Error{
				Code:    CodePartialFailure,
				Message: "部分路径无法读取",
			},
		}
	}
	return Outcome{ExitCode: ExitOK, Report: report}
}

func interruptOutcome() Outcome {
	return Outcome{
		ExitCode: ExitInterrupted,
		Err:      &Error{Code: CodeIOError, Message: "interrupted"},
	}
}

func topLevelAccessError(root string, err error) Outcome {
	if os.IsNotExist(err) {
		return Outcome{
			ExitCode: ExitNotFound,
			Err:      &Error{Code: CodeNotFound, Message: FormatNotFound(root)},
		}
	}
	if os.IsPermission(err) {
		return Outcome{
			ExitCode: ExitPermission,
			Err:      &Error{Code: CodePermissionDenied, Message: FormatPermission(root)},
		}
	}
	return Outcome{
		ExitCode: ExitPartial,
		Err:      &Error{Code: CodeIOError, Message: err.Error()},
	}
}

type walker struct {
	ctx       context.Context
	root      string
	req       ScanRequest
	report    *EmptyReport
	seen      map[string]string
	ancestors map[dirKey]struct{}
	open      func(string) (directory, error)
}

// 先确认节点可访问，再按相对路径和裸名排除。根自身不参与 glob。
func (w *walker) inspect(path string) (os.FileInfo, error) {
	info, err := lstatNode(path)
	if err == nil && path != w.root && len(w.req.Exclude) > 0 {
		rel, rerr := filepath.Rel(w.root, path)
		if rerr != nil {
			rel = path
		}
		if MatchExclude(rel, info.Name(), w.req.Exclude) {
			return nil, nil
		}
	}
	return info, err
}

func (w *walker) visit(path string) error {
	if err := w.ctx.Err(); err != nil {
		return err
	}
	info, err := w.inspect(path)
	if err != nil {
		if path == w.root {
			return err
		}
		appendDeepError(w.report, path, err)
		return nil
	}
	if info == nil {
		return nil
	}

	if isSkippedLink(info, path) {
		return w.visitLink(path)
	}

	if info.IsDir() {
		return w.enterDir(path)
	}

	if info.Mode().IsRegular() {
		w.report.VisitedFiles++
		if info.Size() == 0 {
			addItem(w.report, w.seen, path, KindFile, w.req.Kinds)
		}
	}
	return nil
}

func (w *walker) visitLink(path string) error {
	if !w.req.Follow {
		w.report.SkippedLinks++
		w.report.SkippedPaths = append(w.report.SkippedPaths, path)
		return nil
	}

	targetInfo, err := os.Stat(linkProbePath(path))
	if err != nil {
		if path == w.root && os.IsPermission(err) {
			return err
		}
		appendDeepError(w.report, path, err)
		return nil
	}
	if !targetInfo.IsDir() {
		// 文件符号链接即使用了 -L 也不报成空文件。
		w.report.SkippedLinks++
		w.report.SkippedPaths = append(w.report.SkippedPaths, path)
		return nil
	}

	return w.enterDir(path)
}

func (w *walker) enterDir(path string) error {
	if w.req.Follow {
		if id, ok := dirID(path); ok {
			if _, onChain := w.ancestors[id]; onChain {
				w.report.Errors = append(w.report.Errors, ScanError{
					Path:    path,
					Code:    CodeSymlinkLoop,
					Message: "跟随目录链接时检测到环（目标为当前路径祖先）",
				})
				return nil
			}
			w.ancestors[id] = struct{}{}
			defer delete(w.ancestors, id)
		}
	}

	w.report.VisitedDirs++
	boundary := w.req.MaxDepth != nil && childDepth(w.root, path) > *w.req.MaxDepth
	entries, readErr := w.readChildren(path, boundary)
	if err := w.ctx.Err(); err != nil {
		return err
	}
	if readErr != nil {
		if path == w.root {
			return readErr
		}
		appendDeepError(w.report, path, readErr)
		return nil
	}
	if !entries.nonempty && (w.req.MaxDepth == nil || nodeDepth(w.root, path) <= *w.req.MaxDepth) {
		addItem(w.report, w.seen, path, KindDir, w.req.Kinds)
		return nil
	}

	// 只在本层成功读完后提交计数和候选，避免读取中途失败留下半份报告。
	w.report.VisitedFiles += entries.files
	// 按同层名称排序，保留多根去重、深度优先错误和 -vv 跳过链接的顺序。
	slices.SortFunc(entries.pending, func(a, b child) int { return strings.Compare(a.path, b.path) })
	for _, child := range entries.pending {
		if err := w.ctx.Err(); err != nil {
			return err
		}
		switch {
		case child.err != nil:
			appendDeepError(w.report, child.path, child.err)
		case child.emptyFile:
			addItem(w.report, w.seen, child.path, KindFile, w.req.Kinds)
		default:
			// 递归前重新确认类型，避免把排队期间替换成的链接当成普通目录。
			if err := w.visit(child.path); err != nil {
				return err
			}
		}
	}
	return nil
}

func appendDeepError(report *EmptyReport, path string, err error) {
	code := CodeIOError
	if os.IsPermission(err) {
		code = CodePermissionDenied
	} else if os.IsNotExist(err) {
		code = CodeNotFound
	}
	report.Errors = append(report.Errors, ScanError{
		Path:    path,
		Code:    code,
		Message: err.Error(),
	})
}

func addItem(report *EmptyReport, seen map[string]string, display, kind string, kinds KindSet) {
	if !kinds.Allows(kind) {
		return
	}
	key := absKey(display)
	if prev, ok := seen[key]; ok {
		if prev == display || (!hasParent(prev) && !hasParent(display)) {
			return
		}
		// 两个已访问的路径可能只在词法清理后相同。仅碰撞时核实，保留兄弟链接的独立路径。
		left, haveLeft := dirID(prev)
		right, haveRight := dirID(display)
		if haveLeft && haveRight && left == right {
			return
		}
		if haveRight {
			key += "\x00id:" + string(right)
		} else {
			key += "\x00path:" + display
		}
		if _, ok := seen[key]; ok {
			return
		}
	}
	seen[key] = display
	report.Items = append(report.Items, Item{Path: display, Kind: kind})
}

// Unix 逐段解析链接后的 ..，不能在打开子项前用 Join 折叠。
func childPath(dir, name string) string {
	if hasParent(dir) {
		return strings.TrimSuffix(dir, "/") + "/" + name
	}
	return filepath.Join(dir, name)
}

func hasParent(p string) bool {
	return filepath.Separator == '/' && (strings.Contains(p, "/../") || strings.HasSuffix(p, "/.."))
}

func absKey(p string) string {
	abs, err := filepath.Abs(p)
	if err != nil {
		abs = filepath.Clean(p)
	}
	if runtime.GOOS == "windows" {
		return strings.ToLower(abs)
	}
	return abs
}
