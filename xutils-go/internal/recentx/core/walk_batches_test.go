package core

import (
	"context"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"testing"
	"time"
)

// 按指定顺序和批次边界喂入真实目录项，支持在最后一批同时报告错误。
type dirFeed struct {
	entries       []fs.DirEntry
	last          error
	reads, closes int
	onRead        func()
	onClose       func()
}

func (f *dirFeed) ReadDir(n int) ([]fs.DirEntry, error) {
	if n < 1 || n > dirBatchSize || f.closes != 0 {
		panic("目录读取越界或已关闭")
	}
	f.reads++
	if f.onRead != nil {
		f.onRead()
	}
	k := min(n, len(f.entries))
	out := f.entries[:k]
	f.entries = f.entries[k:]
	if len(f.entries) != 0 {
		return out, nil
	}
	return out, f.last
}

func (f *dirFeed) Close() error {
	f.closes++
	if f.onClose != nil {
		f.onClose()
	}
	return nil
}

func reversedEntries(t *testing.T, path string) []fs.DirEntry {
	t.Helper()
	items, err := os.ReadDir(path)
	if err != nil {
		t.Fatal(err)
	}
	slices.Reverse(items)
	return items
}

func TestScanCrossBatchTies(t *testing.T) {
	root := t.TempDir()
	const n = dirBatchSize*2 + 3
	k := 9
	for i := 0; i < n; i++ {
		p := filepath.Join(root, fmt.Sprintf("file-%03d.%d", i, i%2))
		writeFile(t, p, "")
		chtimes(t, p, time.Unix(1700000000, 0))
	}
	for _, top := range []*int{&k, nil} {
		dir := &dirFeed{entries: reversedEntries(t, root), last: io.EOF}
		req := ScanRequest{Root: root, Top: top, Group: true, GroupBy: GroupByExtension}
		out := scan(t.Context(), req, func(string) (directory, error) { return dir, nil })
		want := n
		if top != nil {
			want = *top
		}
		r := out.Report
		if dir.reads != 3 || dir.closes != 1 || out.ExitCode != ExitOK || r == nil || r.Count != want || r.VisitedFiles != n || len(r.Groups) != 2 {
			t.Fatalf("批次数 %d，关闭 %d，结果 %+v", dir.reads, dir.closes, out)
		}
		for i, f := range r.Files {
			wantPath := filepath.Join(root, fmt.Sprintf("file-%03d.%d", i, i%2))
			if f.Path != wantPath || r.Groups[i%2].Files[i/2].Path != wantPath {
				t.Fatalf("第%d项为 %q，期望 %q", i, f.Path, wantPath)
			}
		}
	}
}

func TestScanPartialReadAndCancellation(t *testing.T) {
	root := t.TempDir()
	child := filepath.Join(root, "child")
	writeFile(t, filepath.Join(root, "good"), "")
	writeFile(t, filepath.Join(child, "listed"), "")
	t.Run("根失败不返回部分排名", func(t *testing.T) {
		d := &dirFeed{entries: reversedEntries(t, root), last: fs.ErrPermission}
		out := scan(t.Context(), ScanRequest{Root: root}, func(string) (directory, error) { return d, nil })
		if d.closes != 1 || out.ExitCode != ExitPermission || out.Report != nil || out.Err == nil || out.Err.Code != CodePermissionDenied {
			t.Fatalf("关闭 %d，结果 %+v", d.closes, out)
		}
	})
	t.Run("子目录保留同批可读项", func(t *testing.T) {
		d := &dirFeed{entries: reversedEntries(t, child), last: fs.ErrPermission}
		out := scan(t.Context(), ScanRequest{Root: root}, func(path string) (directory, error) {
			if path == child {
				return d, nil
			}
			return os.Open(path)
		})
		r := out.Report
		if d.closes != 1 || out.ExitCode != ExitPartial || out.Err == nil || out.Err.Code != CodePartialFailure || r == nil || r.Count != 2 || len(r.Errors) != 1 || r.Errors[0].Path != child || r.Errors[0].Code != CodePermissionDenied {
			t.Fatalf("关闭 %d，结果 %+v，报告 %+v", d.closes, out, r)
		}
	})
	t.Run("批内取消", func(t *testing.T) {
		ctx, cancel := context.WithCancel(t.Context())
		defer cancel()
		d := &dirFeed{entries: reversedEntries(t, root), last: io.EOF, onRead: cancel}
		out := scan(ctx, ScanRequest{Root: root}, func(string) (directory, error) { return d, nil })
		if d.reads != 1 || d.closes != 1 || out.ExitCode != ExitInterrupted || out.Report != nil {
			t.Fatalf("读取 %d，关闭 %d，结果 %+v", d.reads, d.closes, out)
		}
	})
}

func TestScanPendingDirectoriesRecheckedAndOrdered(t *testing.T) {
	root := t.TempDir()
	target := t.TempDir()
	writeFile(t, filepath.Join(target, "outside"), "")
	// a 的后代按目录段排在 a- 前；完整路径直接比较会把顺序颠倒。
	for _, name := range []string{"a/gone", "a/link", "a-/gone", "a-/link", "a-err", "a-link"} {
		if err := os.MkdirAll(filepath.Join(root, name), 0700); err != nil {
			t.Fatal(err)
		}
	}
	out := scan(t.Context(), ScanRequest{Root: root}, func(path string) (directory, error) {
		items := reversedEntries(t, path)
		return &dirFeed{entries: items, last: io.EOF, onClose: func() {
			for _, item := range items {
				name := item.Name()
				if name == "a" || name == "a-" {
					continue
				}
				child := filepath.Join(path, name)
				if err := os.Remove(child); err != nil {
					t.Fatal(err)
				}
				if name == "link" || name == "a-link" {
					if !makeDirLink(t, child, target) {
						t.Fatal("目录链接夹具失败")
					}
				}
			}
		}}, nil
	})
	r := out.Report
	if out.ExitCode != ExitPartial || r == nil || r.Count != 0 || r.SkippedLinks != 3 || len(r.Errors) != 3 {
		t.Fatalf("结果 %+v 报告 %+v", out, r)
	}
	for i, name := range []string{"a/gone", "a-/gone", "a-err"} {
		if r.Errors[i].Code != CodeNotFound || r.Errors[i].Path != filepath.Join(root, name) {
			t.Errorf("错误顺序 %+v", r.Errors)
		}
	}
	for i, name := range []string{"a/link", "a-/link", "a-link"} {
		if r.SkippedPaths[i] != filepath.Join(root, name) {
			t.Errorf("链接顺序 %+v", r.SkippedPaths)
		}
	}
}

func TestScanDeepWithOneOpenDirectory(t *testing.T) {
	root := t.TempDir()
	path := root
	const depth = 64
	for range depth {
		path = filepath.Join(path, "d")
	}
	writeFile(t, filepath.Join(path, "leaf"), "")
	open, opened := 0, 0
	out := scan(t.Context(), ScanRequest{Root: root}, func(dir string) (directory, error) {
		if open != 0 {
			t.Fatal("父目录仍占用句柄")
		}
		open++
		opened++
		return &dirFeed{entries: reversedEntries(t, dir), last: io.EOF, onClose: func() { open-- }}, nil
	})
	if open != 0 || opened != depth+1 || out.ExitCode != ExitOK || out.Report.Count != 1 || out.Report.VisitedDirs != depth+1 {
		t.Fatalf("未关闭 %d，打开次数 %d，结果 %+v", open, opened, out)
	}
}
