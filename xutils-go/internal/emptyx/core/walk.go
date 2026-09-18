package core

import (
	"context"
	"errors"
	"io/fs"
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

// Scan 对顶层路径做只读遍历，列出零字节文件与空目录。kinds 在写入 items 时过滤。文件系统是 I/O。
func Scan(ctx context.Context, roots []string, kinds KindSet) Outcome {
	if err := ctx.Err(); err != nil {
		return interruptOutcome()
	}

	for _, root := range roots {
		info, err := os.Lstat(root)
		if err != nil {
			return topLevelStatError(root, err)
		}
		_ = info
	}

	report := NewReport(roots)
	seen := map[string]struct{}{}

	for _, root := range roots {
		if err := ctx.Err(); err != nil {
			return interruptOutcome()
		}
		if err := walkRoot(ctx, root, report, seen, kinds); err != nil {
			if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
				return interruptOutcome()
			}
			return Outcome{
				ExitCode: ExitPartial,
				Report:   report,
				Err:      &Error{Code: CodeIOError, Message: err.Error()},
			}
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

func topLevelStatError(root string, err error) Outcome {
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

func walkRoot(ctx context.Context, root string, report *EmptyReport, seen map[string]struct{}, kinds KindSet) error {
	return filepath.WalkDir(root, func(path string, d fs.DirEntry, err error) error {
		if ctx.Err() != nil {
			return ctx.Err()
		}
		display := displayPath(root, path)
		if err != nil {
			appendDeepError(report, display, err)
			if d != nil && d.IsDir() {
				return fs.SkipDir
			}
			return nil
		}

		info, infoErr := d.Info()
		if infoErr != nil {
			appendDeepError(report, display, infoErr)
			if d.IsDir() {
				return fs.SkipDir
			}
			return nil
		}

		if isSkippedLink(info, path) {
			report.SkippedLinks++
			report.SkippedPaths = append(report.SkippedPaths, display)
			if d.IsDir() || info.IsDir() {
				return fs.SkipDir
			}
			return nil
		}

		if d.IsDir() {
			report.VisitedDirs++
			entries, readErr := os.ReadDir(path)
			if readErr != nil {
				appendDeepError(report, display, readErr)
				return fs.SkipDir
			}
			if len(entries) == 0 {
				addItem(report, seen, display, KindDir, kinds)
			}
			return nil
		}

		if info.Mode().IsRegular() {
			report.VisitedFiles++
			if info.Size() == 0 {
				addItem(report, seen, display, KindFile, kinds)
			}
		}
		return nil
	})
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

func addItem(report *EmptyReport, seen map[string]struct{}, display, kind string, kinds KindSet) {
	if !kinds.Allows(kind) {
		return
	}
	key := absKey(display)
	if _, ok := seen[key]; ok {
		return
	}
	seen[key] = struct{}{}
	report.Items = append(report.Items, Item{Path: display, Kind: kind})
}

func displayPath(root, path string) string {
	rel, err := filepath.Rel(root, path)
	if err != nil || rel == "." {
		return root
	}
	if strings.HasPrefix(rel, "..") {
		return path
	}
	return filepath.Join(root, rel)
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
