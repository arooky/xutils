package core

import (
	"cmp"
	"context"
	"errors"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

// Scan 对顶层目录做只读遍历，按选用时间戳选出最近普通文件。文件系统时间是 I/O。
func Scan(ctx context.Context, req ScanRequest) Outcome {
	return scan(ctx, req, func(path string) (directory, error) { return os.Open(path) })
}

func scan(ctx context.Context, req ScanRequest, openDir func(string) (directory, error)) Outcome {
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
	w := walker{req: req, report: report, rank: rank}
	if err := w.walk(ctx, openDir); err != nil {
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

const dirBatchSize = 256

type directory interface {
	ReadDir(int) ([]fs.DirEntry, error)
	Close() error
}

type walker struct {
	req     ScanRequest
	report  *RecentReport
	rank    *recentRank
	pending []string
}

// 分批处理文件，只暂存待访问的子目录路径。打开下一目录前关闭当前句柄，
// 深链不叠加目录句柄或滞留父级批次。全局排名不依赖目录返回的顺序。
func (w *walker) walk(ctx context.Context, open func(string) (directory, error)) error {
	w.pending = append(w.pending, w.req.Root)
	for len(w.pending) > 0 {
		if err := ctx.Err(); err != nil {
			return err
		}
		last := len(w.pending) - 1
		path := w.pending[last]
		w.pending[last] = ""
		w.pending = w.pending[:last]

		if path != w.req.Root {
			// 目录可能在排队期间消失或被替换为链接，临近访问时再检查。
			info, err := os.Lstat(path)
			if err != nil {
				appendDeepError(w.report, path, err)
				continue
			}
			if !w.include(path, info) {
				continue
			}
			if !info.IsDir() {
				appendDeepError(w.report, path, errors.New(FormatNotADirectory(path)))
				continue
			}
		}
		w.report.VisitedDirs++
		if w.req.MaxDepth != nil && filesInDirDepth(w.req.Root, path) > *w.req.MaxDepth {
			continue
		}
		d, err := open(path)
		if err == nil {
			err = w.read(ctx, path, d)
			if closeErr := d.Close(); err == nil {
				err = closeErr
			}
		}
		if ctx.Err() != nil {
			return ctx.Err()
		}
		if err != nil {
			if path == w.req.Root {
				return err
			}
			appendDeepError(w.report, path, err)
		}
	}

	// 保持原来逐级按名称访问时的诊断顺序，只排序实际需要报告的路径。
	slices.SortFunc(w.report.SkippedPaths, compareWalkPath)
	slices.SortFunc(w.report.Errors, func(a, b ScanError) int {
		return compareWalkPath(a.Path, b.Path)
	})
	return ctx.Err()
}

func (w *walker) read(ctx context.Context, dir string, d directory) error {
	for {
		if err := ctx.Err(); err != nil {
			return err
		}
		entries, err := d.ReadDir(dirBatchSize)
		// ReadDir 可能同时返回有效条目和错误。先处理条目，再交给调用方区分根和子目录失败。
		// 目录项名是单个路径段。每批按首项求一次展示前缀，避免对所有文件重复清理父路径。
		var prefix string
		if len(entries) != 0 {
			prefix, _ = filepath.Split(childPath(dir, entries[0].Name()))
		}
		for _, entry := range entries {
			if err := ctx.Err(); err != nil {
				return err
			}
			path := prefix + entry.Name()
			if entry.IsDir() {
				w.pending = append(w.pending, path)
				continue
			}
			info, infoErr := entry.Info()
			if infoErr != nil {
				appendDeepError(w.report, path, infoErr)
				continue
			}
			if !w.include(path, info) || !info.Mode().IsRegular() {
				continue
			}
			if w.req.MaxDepth != nil && fileDepth(w.req.Root, path) > *w.req.MaxDepth {
				continue
			}
			w.report.VisitedFiles++
			mt, at, ct := fileTimes(info)
			w.rank.add(FileEntry{Path: path, Mtime: mt, Atime: at, Ctime: ct})
		}
		if err == io.EOF {
			return nil
		}
		if err != nil {
			return err
		}
	}
}

// 链接检查先于排除，排除先于深度截断。根自身不参与 glob。
func (w *walker) include(path string, info fs.FileInfo) bool {
	if isSkippedLink(info, path) {
		w.report.SkippedLinks++
		w.report.SkippedPaths = append(w.report.SkippedPaths, path)
		return false
	}
	if len(w.req.Exclude) == 0 {
		return true
	}
	rel, err := filepath.Rel(w.req.Root, path)
	if err != nil {
		rel = path
	}
	return !MatchExclude(rel, info.Name(), w.req.Exclude)
}

// 同级按名称字节排序，分隔符代表该段结束，故 a/z 排在 a- 之前。
// 仅用于诊断，文件排名继续按完整路径字节排序。
func compareWalkPath(a, b string) int {
	for i := 0; i < min(len(a), len(b)); i++ {
		if a[i] == b[i] {
			continue
		}
		if a[i] == filepath.Separator {
			return -1
		}
		if b[i] == filepath.Separator {
			return 1
		}
		return cmp.Compare(a[i], b[i])
	}
	return cmp.Compare(len(a), len(b))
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
