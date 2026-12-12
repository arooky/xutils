package core

import (
	"context"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// Scan 对顶层目录做只读遍历，按选用时间戳选出最近普通文件。文件系统时间是 I/O。
func Scan(ctx context.Context, req ScanRequest) Outcome {
	if err := ctx.Err(); err != nil {
		return interruptOutcome()
	}

	now := req.Now
	if now.IsZero() {
		now = time.Now()
	}

	// 尾分隔符会使操作系统解析到链接目标；仅去尾分隔符检查节点自身，保留根路径。
	statRoot := req.Root
	minLen := len(filepath.VolumeName(statRoot)) + 1
	for len(statRoot) > minLen && os.IsPathSeparator(statRoot[len(statRoot)-1]) {
		statRoot = statRoot[:len(statRoot)-1]
	}
	info, err := os.Lstat(statRoot)
	if err != nil {
		return topLevelStatError(req.Root, err)
	}
	if isSkippedLink(info, req.Root) || !info.IsDir() {
		return Outcome{
			ExitCode: ExitInvalidInput,
			Err:      &Error{Code: CodeNotADirectory, Message: FormatNotADirectory(req.Root)},
		}
	}

	if req.TimeField == "" {
		req.TimeField = TimeMtime
	}
	report := NewReport(req.Root, req.Within, req.Top, req.MaxDepth, req.Exclude)
	report.TimeField = req.TimeField
	report.Since, report.Until = req.Bounds.Since, req.Bounds.Until
	top := 0
	if req.Top != nil {
		top = *req.Top
	}
	rank := newRecentRank(now, req.WithinDur, top, req.TimeField)
	rank.bounds = req.Bounds
	if err := visit(ctx, req, report, rank, req.Root, fs.FileInfoToDirEntry(info)); err != nil {
		if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
			return interruptOutcome()
		}
		// 列出根目录本身失败是顶层错误，不把空结果伪装成部分成功。
		return topLevelStatError(req.Root, err)
	}

	selected := rank.finish()
	applyStamps(selected, req.TimeField)
	report.Files = selected
	report.Count = len(selected)
	if req.Group {
		report.Group = true
		by := req.GroupBy
		if by == "" {
			by = GroupByDirectory
		}
		report.Groups = GroupFilesBy(selected, by)
		if req.ExplicitGroupBy {
			report.GroupBy = by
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

// WalkDir 内部会清理根路径。这里直接递归已排序的 ReadDir 结果，保留 Unix 链接后的 .. 和非 UTF-8 文件名。
func visit(ctx context.Context, req ScanRequest, report *RecentReport, rank *recentRank, path string, d fs.DirEntry) error {
	root := req.Root
	if ctx.Err() != nil {
		return ctx.Err()
	}
	info, infoErr := d.Info()
	if infoErr != nil {
		if path == root {
			return infoErr
		}
		appendDeepError(report, path, infoErr)
		return nil
	}

	if isSkippedLink(info, path) {
		report.SkippedLinks++
		report.SkippedPaths = append(report.SkippedPaths, path)
		return nil
	}

	// 排除先于深度截断（设计文档 §2.2）；根自身不参与 glob。
	if path != root && len(req.Exclude) > 0 {
		rel, rerr := filepath.Rel(root, path)
		if rerr != nil {
			rel = path
		}
		if MatchExclude(rel, d.Name(), req.Exclude) {
			return nil
		}
	}

	if d.IsDir() {
		report.VisitedDirs++
		if req.MaxDepth != nil && filesInDirDepth(root, path) > *req.MaxDepth {
			return nil
		}
		entries, err := os.ReadDir(path)
		if err != nil {
			if path == root {
				return err
			}
			appendDeepError(report, path, err)
			return nil
		}
		for _, entry := range entries {
			if err := visit(ctx, req, report, rank, childPath(path, entry.Name()), entry); err != nil {
				return err
			}
		}
		return nil
	}

	if info.Mode().IsRegular() {
		if req.MaxDepth != nil && fileDepth(root, path) > *req.MaxDepth {
			return nil
		}
		report.VisitedFiles++
		mt, at, ct := fileTimes(info)
		rank.add(FileEntry{
			Path:  path,
			Mtime: mt,
			Atime: at,
			Ctime: ct,
		})
	}
	return nil
}

func appendDeepError(report *RecentReport, path string, err error) {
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
