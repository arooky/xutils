package core

import (
	"context"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

// 包装真实目录，控制批次边界和故障时机，不依赖文件系统枚举顺序或计时。
type observedDir struct {
	read  func(int) ([]os.DirEntry, error)
	close func() error
}

func (d observedDir) ReadDir(n int) ([]os.DirEntry, error) { return d.read(n) }
func (d observedDir) Close() error                         { return d.close() }

func TestBatchesAndHandleLifetime(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "同级")
	mkdirAll(t, dir)
	const width = 2*entryBatch + 3
	for i := range width {
		if err := os.WriteFile(filepath.Join(dir, fmt.Sprint(i)), []byte("x"), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	names, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		name    string
		hit     int
		depth   *int
		kinds   KindSet
		exclude []string
	}{
		{"first", 0, nil, AllKinds(), nil},
		{"last", width - 1, nil, AllKinds(), nil},
		{"none", -1, nil, AllKinds(), nil},
		{"dirs", 0, nil, KindSet{Dir: true}, nil},
		{"excluded", 0, nil, AllKinds(), []string{"[0-9]*"}},
		{"boundary", 0, new(int), AllKinds(), nil},
		{"boundary-files", 0, new(int), KindSet{File: true}, nil},
	} {
		t.Run(tc.name, func(t *testing.T) {
			var want []Item
			if tc.hit >= 0 {
				p := filepath.Join(dir, names[tc.hit].Name())
				writeEmpty(t, p)
				t.Cleanup(func() {
					if err := os.WriteFile(p, []byte("x"), 0o600); err != nil {
						t.Error(err)
					}
				})
				if tc.depth == nil && tc.kinds.File && len(tc.exclude) == 0 {
					want = []Item{{Path: p, Kind: KindFile}}
				}
			}
			live, opens, reads, count := 0, 0, 0, 0
			open := func(p string) (directory, error) {
				if live != 0 {
					t.Fatal("下钻前应关闭父目录")
				}
				d, err := openDirectory(p)
				if err != nil {
					return nil, err
				}
				live++
				opens++
				read := d.ReadDir
				if p == dir {
					read = func(n int) ([]os.DirEntry, error) {
						reads++
						if n <= 0 || n > entryBatch || (tc.depth != nil && n != 1) {
							t.Fatalf("单次请求 %d 项", n)
						}
						if count == len(names) {
							return nil, io.EOF
						}
						start := count
						count = min(count+n, len(names))
						return names[start:count], nil
					}
				}
				return observedDir{read, func() error { live--; return d.Close() }}, nil
			}
			out := scan(t.Context(), ScanRequest{Roots: []string{root}, MaxDepth: tc.depth, Kinds: tc.kinds, Exclude: tc.exclude}, open)
			wantRead, wantFiles := width, width
			if tc.depth != nil {
				wantRead, wantFiles = 1, 0
			}
			if len(tc.exclude) > 0 {
				wantFiles = 0
			}
			if out.ExitCode != ExitOK || out.Report == nil || !slices.Equal(out.Report.Items, want) ||
				out.Report.VisitedDirs != 2 || out.Report.VisitedFiles != wantFiles ||
				count != wantRead || (tc.depth != nil && reads != 1) || opens != 2 || live != 0 {
				t.Fatalf("结果=%+v 读取次数=%d 项数=%d 打开=%d 未关闭=%d", out.Report, reads, count, opens, live)
			}
			t.Logf("读取次数=%d 项数=%d 打开=%d 同时打开上限=1 未关闭=%d", reads, count, opens, live)
		})
	}
}

func TestInterruptedDirectoryRead(t *testing.T) {
	root := t.TempDir()
	failed := filepath.Join(root, "failed")
	mkdirAll(t, failed)
	good := filepath.Join(root, "good")
	writeEmpty(t, good)
	for _, name := range []string{"a", "b"} {
		writeEmpty(t, filepath.Join(failed, name))
	}
	for _, tc := range []string{"deep", "root", "boundary", "no-progress", "cancel"} {
		t.Run(tc, func(t *testing.T) {
			ctx, cancel := context.WithCancel(t.Context())
			defer cancel()
			req := ScanRequest{Roots: []string{root}, Kinds: AllKinds()}
			if tc == "root" {
				req.Roots = []string{good, failed}
			}
			if tc == "boundary" {
				req.MaxDepth = new(int)
			}
			calls, closes := 0, 0
			open := func(p string) (directory, error) {
				d, err := openDirectory(p)
				if err != nil || p != failed {
					return d, err
				}
				return observedDir{func(n int) ([]os.DirEntry, error) {
					calls++
					if tc == "no-progress" {
						return nil, nil
					}
					batch, err := d.ReadDir(1)
					if err != nil {
						t.Fatalf("应有真实目录项：%v", err)
					}
					if tc == "cancel" {
						cancel()
						return batch, nil
					}
					if tc == "boundary" || calls == 2 {
						return batch, io.ErrUnexpectedEOF
					}
					return batch, nil
				}, func() error { closes++; return d.Close() }}, nil
			}
			out := scan(ctx, req, open)
			wantCalls := 1
			if tc == "root" || tc == "deep" {
				wantCalls = 2
			}
			if calls != wantCalls || closes != 1 {
				t.Fatalf("读取=%d 关闭=%d", calls, closes)
			}
			switch tc {
			case "cancel":
				if out.ExitCode != ExitInterrupted || out.Report != nil {
					t.Fatalf("取消泄露结果：%+v", out)
				}
			case "root":
				if out.ExitCode != ExitPartial || out.Report != nil || out.Err == nil || out.Err.Code != CodeIOError {
					t.Fatalf("根读取错误：%+v", out)
				}
			default:
				r := out.Report
				if out.ExitCode != ExitPartial || out.Err == nil || out.Err.Code != CodePartialFailure || r == nil ||
					len(r.Errors) != 1 || r.Errors[0].Path != failed || r.Errors[0].Code != CodeIOError ||
					r.VisitedFiles != 1 || !slices.Equal(r.Items, []Item{{Path: good, Kind: KindFile}}) {
					t.Fatalf("深层读取失败只保留成功分支：%+v", r)
				}
			}
		})
	}
}

func TestChangedEntriesAndErrorOrder(t *testing.T) {
	root := t.TempDir()
	sub := filepath.Join(root, "a")
	mkdirAll(t, sub)
	missing := filepath.Join(root, "a!")
	inserted := filepath.Join(root, "新增")
	writeEmpty(t, missing)
	deleted := filepath.Join(sub, "删除")
	writeEmpty(t, deleted)
	open := func(p string) (directory, error) {
		d, err := openDirectory(p)
		if err != nil {
			return nil, err
		}
		calls := 0
		return observedDir{func(n int) ([]os.DirEntry, error) {
			calls++
			if calls == 1 {
				entries, err := d.ReadDir(n)
				if err != nil {
					t.Fatal(err)
				}
				if p == root {
					// 先交出 a! 后交出 a。错误仍须先处理 a 的子树。
					slices.SortFunc(entries, func(a, b os.DirEntry) int { return -strings.Compare(a.Name(), b.Name()) })
					if err := os.Remove(missing); err != nil {
						t.Fatal(err)
					}
				} else if err := os.Remove(deleted); err != nil {
					t.Fatal(err)
				}
				return entries, nil
			}
			if p == root && calls == 2 {
				// 新项是否被操作系统返回不确定，在这里明确模拟下一批可见。
				writeEmpty(t, inserted)
				info, err := os.Lstat(inserted)
				if err != nil {
					t.Fatal(err)
				}
				return []os.DirEntry{fs.FileInfoToDirEntry(info)}, nil
			}
			return nil, io.EOF
		}, d.Close}, nil
	}
	out := scan(t.Context(), ScanRequest{Roots: []string{root}, Kinds: AllKinds()}, open)
	r := out.Report
	if out.ExitCode != ExitPartial || r == nil || len(r.Errors) != 2 || r.Errors[0].Path != deleted || r.Errors[1].Path != missing ||
		r.Errors[0].Code != CodeNotFound || r.Errors[1].Code != CodeNotFound || r.EmptyDirs != 0 ||
		!slices.Equal(r.Items, []Item{{Path: inserted, Kind: KindFile}}) {
		t.Fatalf("已见名字消失不能报告父目录为空：%+v", r)
	}
}

func TestQueuedDirectoryReplacedWithLink(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "目录")
	mkdirAll(t, dir)
	target := t.TempDir()
	writeEmpty(t, filepath.Join(target, "不进入"))
	open := func(p string) (directory, error) {
		if p != root {
			t.Fatalf("缺省不能进入替换后的目录链接：%s", p)
		}
		d, err := openDirectory(p)
		if err != nil {
			return nil, err
		}
		return observedDir{d.ReadDir, func() error {
			if err := d.Close(); err != nil {
				t.Fatal(err)
			}
			if err := os.Remove(dir); err != nil {
				t.Fatal(err)
			}
			if !makeDirLink(t, dir, target) {
				t.Fatal("无法建立目录链接夹具")
			}
			return nil
		}}, nil
	}
	out := scan(t.Context(), ScanRequest{Roots: []string{root}, Kinds: AllKinds()}, open)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 0 || !slices.Equal(out.Report.SkippedPaths, []string{dir}) {
		t.Fatalf("应按新类型跳过链接，父目录也非空：%+v", out.Report)
	}
}

func BenchmarkScanWideDirectory(b *testing.B) {
	root := b.TempDir()
	const width = 1024
	for i := range width {
		if err := os.WriteFile(filepath.Join(root, fmt.Sprint(i)), []byte("x"), 0o600); err != nil {
			b.Fatal(err)
		}
	}
	req := ScanRequest{Roots: []string{root}, Kinds: AllKinds()}
	b.ReportAllocs()
	for b.Loop() {
		out := Scan(b.Context(), req)
		if out.ExitCode != ExitOK || out.Report.VisitedFiles != width || len(out.Report.Items) != 0 {
			b.Fatalf("目录扫描不完整：%+v", out.Report)
		}
	}
}
