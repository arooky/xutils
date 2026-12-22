package core

import (
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"sort"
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
	if err := ctx.Err(); err != nil {
		return interruptOutcome()
	}

	for _, root := range req.Roots {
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
		if err := walkRoot(ctx, root, report, seen, req); err != nil {
			if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
				return interruptOutcome()
			}
			// 根目录访问失败不属于深层部分失败，也不泄露先前根的部分报告。
			return topLevelAccessError(root, err)
		}
	}

	sort.Slice(report.Items, func(i, j int) bool {
		return report.Items[i].Path < report.Items[j].Path
	})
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

func walkRoot(ctx context.Context, root string, report *EmptyReport, seen map[string]string, req ScanRequest) error {
	ancestors := map[dirKey]struct{}{}
	return visit(ctx, root, root, report, seen, req, ancestors)
}

// visit 递归访问一个节点。不用 filepath.WalkDir：它不进入符号链接目录，无法做祖先链 push/pop。
func visit(ctx context.Context, root, path string, report *EmptyReport, seen map[string]string, req ScanRequest, ancestors map[dirKey]struct{}) error {
	if ctx.Err() != nil {
		return ctx.Err()
	}

	info, err := lstatNode(path)
	if err != nil {
		if path == root {
			return err
		}
		appendDeepError(report, path, err)
		return nil
	}

	display := path

	// 排除先于深度截断与跟随（设计文档 §2.2）；根自身不参与 glob。
	if path != root && len(req.Exclude) > 0 {
		rel, rerr := filepath.Rel(root, path)
		if rerr != nil {
			rel = path
		}
		if MatchExclude(rel, info.Name(), req.Exclude) {
			return nil
		}
	}

	if isSkippedLink(info, path) {
		return visitLink(ctx, root, path, display, info, report, seen, req, ancestors)
	}

	if info.IsDir() {
		return enterDir(ctx, root, path, display, report, seen, req, ancestors)
	}

	if info.Mode().IsRegular() {
		if !withinDepth(req.MaxDepth, nodeDepth(root, path)) {
			return nil
		}
		report.VisitedFiles++
		if info.Size() == 0 {
			addItem(report, seen, display, KindFile, req.Kinds)
		}
	}
	return nil
}

func visitLink(ctx context.Context, root, path, display string, info os.FileInfo, report *EmptyReport, seen map[string]string, req ScanRequest, ancestors map[dirKey]struct{}) error {
	_ = info
	if !req.Follow {
		report.SkippedLinks++
		report.SkippedPaths = append(report.SkippedPaths, display)
		return nil
	}

	targetInfo, err := os.Stat(linkProbePath(path))
	if err != nil {
		if path == root && os.IsPermission(err) {
			return err
		}
		appendDeepError(report, display, err)
		return nil
	}
	if !targetInfo.IsDir() {
		// 文件符号链接即使用了 -L 也不报成空文件。
		report.SkippedLinks++
		report.SkippedPaths = append(report.SkippedPaths, display)
		return nil
	}

	id, ok := dirID(path)
	if ok {
		if _, onChain := ancestors[id]; onChain {
			report.Errors = append(report.Errors, ScanError{
				Path:    display,
				Code:    CodeSymlinkLoop,
				Message: "跟随目录链接时检测到环（目标为当前路径祖先）",
			})
			return nil
		}
	}
	return enterDir(ctx, root, path, display, report, seen, req, ancestors)
}

func enterDir(ctx context.Context, root, path, display string, report *EmptyReport, seen map[string]string, req ScanRequest, ancestors map[dirKey]struct{}) error {
	var pushed dirKey
	pushedOK := false
	if req.Follow {
		if id, ok := dirID(path); ok {
			if _, onChain := ancestors[id]; onChain {
				// 普通目录沿词法路径不应撞上祖先；防御性跳过以免死循环。
				report.Errors = append(report.Errors, ScanError{
					Path:    display,
					Code:    CodeSymlinkLoop,
					Message: "跟随目录链接时检测到环（目标为当前路径祖先）",
				})
				return nil
			}
			ancestors[id] = struct{}{}
			pushed = id
			pushedOK = true
		}
	}
	if pushedOK {
		defer delete(ancestors, pushed)
	}

	report.VisitedDirs++
	boundary := req.MaxDepth != nil && childDepth(root, path) > *req.MaxDepth
	entries, readErr := readChildren(path, boundary)
	if readErr != nil {
		if path == root {
			return readErr
		}
		appendDeepError(report, display, readErr)
		return nil
	}
	if len(entries) == 0 && withinDepth(req.MaxDepth, nodeDepth(root, path)) {
		addItem(report, seen, display, KindDir, req.Kinds)
	}
	if boundary {
		return nil
	}

	for _, e := range entries {
		child := childPath(path, e.Name())
		if err := visit(ctx, root, child, report, seen, req, ancestors); err != nil {
			return err
		}
	}
	return nil
}

// 普通遍历由 os.ReadDir 按名称排序。深度边界只判断物理目录是否为空，
// 即使首项被排除、隐藏或指向链接，该目录也不为空。
func readChildren(path string, boundary bool) ([]os.DirEntry, error) {
	if !boundary {
		return os.ReadDir(path)
	}
	dir, err := os.OpenFile(path, os.O_RDONLY|directoryFlag, 0)
	if err != nil {
		return nil, err
	}
	defer dir.Close()
	entries, err := dir.ReadDir(1)
	if err == io.EOF && len(entries) == 0 {
		return nil, nil
	}
	return entries, err
}

func withinDepth(max *int, depth int) bool {
	if max == nil {
		return true
	}
	return depth <= *max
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
