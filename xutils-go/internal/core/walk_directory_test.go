package core

import (
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"sync/atomic"
	"testing"
	"time"
)

// 人为拆分与逆序，避免依赖文件系统刚好按某种顺序分批。
type scriptedDirectory struct {
	read  func(n int) ([]fs.DirEntry, error)
	close func() error
}

func (d scriptedDirectory) ReadDir(n int) ([]fs.DirEntry, error) { return d.read(n) }
func (d scriptedDirectory) Close() error                         { return d.close() }

func TestDirectoryBatchesInDFSOrder(t *testing.T) {
	root := t.TempDir()
	first := filepath.Join(root, "a", "first")
	writeFile(t, first, 34)
	mustHardlink(t, first, filepath.Join(root, "m"))
	mustMkdir(t, filepath.Join(root, "z"))
	mustHardlink(t, first, filepath.Join(root, "z", "last"))
	for _, name := range []string{"b", "c", "中文"} {
		writeFile(t, filepath.Join(root, name, "f"), 11)
	}
	for i := range directoryBatch {
		writeFile(t, filepath.Join(root, fmt.Sprintf("skip-%03d", i)), 1)
	}
	all, err := os.ReadDir(root)
	if err != nil {
		t.Fatal(err)
	}
	slices.Reverse(all)
	for _, sortBySize := range []bool{false, true} {
		for _, jobs := range []int{1, 4} {
			var read, closed int
			open := func(path string) (directoryReader, error) {
				if path != root {
					return openDirectory(path)
				}
				return scriptedDirectory{
					read: func(n int) ([]fs.DirEntry, error) {
						if n != directoryBatch {
							t.Fatalf("读取数 %d", n)
						}
						read++
						if read == 1 {
							return all[:n], nil
						}
						return all[n:], io.EOF
					},
					close: func() error { closed++; return nil },
				}, nil
			}
			var files, dirs, size int64
			opts := WalkOptions{MaxDepth: 1, Sort: sortBySize, Jobs: jobs, OneFileSystem: true, TopFiles: 2,
				ExcludePatterns: []string{"skip-*"}, DedupeHardlinks: true,
				Progress: func(f, d, b int64) {
					if f < files || d < dirs || b < size {
						t.Fatalf("进度倒退到 %d/%d/%d", f, d, b)
					}
					files, dirs, size = f, d, b
				},
			}
			rep, failure := statPath(t.Context(), root, opts, open)
			if failure != nil || read != 2 || closed != 1 || rep.Files != 6 || rep.Dirs != 6 ||
				rep.Bytes != 67 || rep.HardlinksDeduped != 2 || len(rep.Errors) != 0 || len(rep.Children) != 5 ||
				files != rep.Files || dirs != rep.Dirs || size != rep.Bytes {
				t.Fatalf("读取 %d 关闭 %d 报告 %+v 失败 %v 进度 %d/%d/%d", read, closed, rep, failure, files, dirs, size)
			}
			order := []string{"a", "b", "c", "z", "中文"}
			if sortBySize {
				order[3], order[4] = order[4], order[3]
			}
			for i, name := range order {
				if filepath.Base(rep.Children[i].Path) != name {
					t.Fatalf("排序 %v 下第 %d 项错误：%s", sortBySize, i, rep.Children[i].Path)
				}
			}
			if rep.Children[0].Bytes != 34 || len(rep.TopFiles.Entries) != 2 || rep.TopFiles.Entries[0].Path != first || rep.TopFiles.Entries[1].Path != filepath.Join(root, "b", "f") {
				t.Fatalf("硬链接归属或榜单错误：%+v", rep.TopFiles)
			}
		}
	}
}

func TestDirectoryReadFailureDoesNotCommitPrefix(t *testing.T) {
	root := t.TempDir()
	bad := filepath.Join(root, "b")
	writeFile(t, filepath.Join(root, "a", "kept"), 7)
	writeFile(t, filepath.Join(bad, "largest"), 700)
	writeFile(t, filepath.Join(bad, "nested", "unseen"), 900)
	writeFile(t, filepath.Join(root, "d", "also-kept"), 5)
	mustMkdir(t, filepath.Join(root, "c"))
	partial, err := os.ReadDir(bad)
	if err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		name              string
		readErr, closeErr error
		code              string
		exit              int
	}{
		{"部分读取", io.ErrUnexpectedEOF, fs.ErrPermission, CodeIOError, 1},
		{"无权限", fs.ErrPermission, nil, CodePermissionDenied, 5},
		{"关闭失败", io.EOF, io.ErrUnexpectedEOF, CodeIOError, 1},
	} {
		t.Run(tc.name, func(t *testing.T) {
			for _, jobs := range []int{1, 4} {
				closed := 0
				open := func(path string) (directoryReader, error) {
					switch path {
					case filepath.Join(root, "c"):
						return nil, fs.ErrNotExist
					case bad:
						count := 0
						return scriptedDirectory{
							read: func(n int) ([]fs.DirEntry, error) {
								count++
								if count == 1 {
									return partial, nil
								}
								return nil, tc.readErr
							},
							close: func() error { closed++; return tc.closeErr },
						}, nil
					}
					return openDirectory(path)
				}
				opts := WalkOptions{Jobs: jobs, MaxDepth: 2, TopFiles: 1}
				rep, failure := statPath(t.Context(), root, opts, open)
				if failure != nil || closed != 1 || rep.Bytes != 12 || rep.Files != 2 || rep.Dirs != 5 ||
					len(rep.Children) != 2 || len(rep.Errors) != 2 || rep.Errors[0].Path != bad ||
					rep.Errors[0].Code != tc.code || rep.Errors[1].Code != CodeNotFound ||
					len(rep.TopFiles.Entries) != 1 || rep.TopFiles.Entries[0].Bytes != 7 {
					t.Fatalf("子项失败泄漏前缀或顺序错误：%+v / %v，关闭 %d 次", rep, failure, closed)
				}
				rep, failure = statPath(t.Context(), bad, opts, open)
				if rep != nil || failure == nil || failure.Code != tc.code || failure.ExitCode() != tc.exit || closed != 2 {
					t.Fatalf("顶层失败：%+v / %v，关闭 %d 次", rep, failure, closed)
				}
			}
		})
	}
}

func TestDirectoryMutationAfterEnumeration(t *testing.T) {
	for _, jobs := range []int{1, 4} {
		root := t.TempDir()
		writeFile(t, filepath.Join(root, "a", "keep"), 12)
		gone := filepath.Join(root, "b")
		mustMkdir(t, gone)
		open := func(path string) (directoryReader, error) {
			f, err := openDirectory(path)
			if err != nil || path != root {
				return f, err
			}
			return scriptedDirectory{read: f.ReadDir, close: func() error {
				if err := f.Close(); err != nil {
					return err
				}
				if err := os.Remove(gone); err != nil {
					return err
				}
				return os.WriteFile(filepath.Join(root, "new"), []byte("late"), 0o600)
			}}, nil
		}
		rep, failure := statPath(t.Context(), root, WalkOptions{Jobs: jobs, TopFiles: 2}, open)
		if failure != nil || rep.Files != 1 || rep.Dirs != 3 || rep.Bytes != 12 || len(rep.TopFiles.Entries) != 1 || len(rep.Errors) != 1 || rep.Errors[0].Path != gone || rep.Errors[0].Code != CodeNotFound {
			t.Fatalf("扫描中增删引起错误结果：%+v / %v", rep, failure)
		}
	}
}

func TestDirectoryCancellationDrainsReaders(t *testing.T) {
	root := t.TempDir()
	for _, name := range []string{"a", "b", "c"} {
		mustMkdir(t, filepath.Join(root, name))
	}
	ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
	defer cancel()
	ready := make(chan struct{})
	var closed atomic.Int32
	open := func(path string) (directoryReader, error) {
		if path == root {
			return openDirectory(path)
		}
		return scriptedDirectory{read: func(n int) ([]fs.DirEntry, error) {
			switch filepath.Base(path) {
			case "a":
				select {
				case <-ready:
					cancel()
				case <-ctx.Done():
				}
			case "b":
				close(ready)
				<-ctx.Done()
			default:
				t.Error("取消时不应启动下一个目录")
			}
			return nil, ctx.Err()
		}, close: func() error { closed.Add(1); return nil }}, nil
	}
	rep, failure := statPath(ctx, root, WalkOptions{Jobs: 2}, open)
	if rep != nil || failure == nil || failure.Code != CodeIOError || !errors.Is(ctx.Err(), context.Canceled) || closed.Load() != 2 {
		t.Fatalf("取消未收齐已启动任务：%+v / %v，关闭 %d，%v", rep, failure, closed.Load(), ctx.Err())
	}
}

func TestDirectorySaturatedDeepTree(t *testing.T) {
	root := t.TempDir()
	dir := root
	const levels = 32
	for range levels {
		for _, sub := range []string{"b", "c", "d"} {
			mustMkdir(t, filepath.Join(dir, sub))
		}
		dir = filepath.Join(dir, "a")
	}
	writeFile(t, filepath.Join(dir, "end"), 23)
	serial, failure := StatPath(root, WalkOptions{MaxDepth: 2, Follow: true})
	if failure != nil || serial.Dirs != 4*levels+1 || serial.Bytes != 23 {
		t.Fatalf("%+v / %v", serial, failure)
	}
	for _, jobs := range []int{2, 4} {
		ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
		rep, failure := StatPathContext(ctx, root, WalkOptions{MaxDepth: 2, Jobs: jobs, Follow: true})
		cancel()
		if failure != nil {
			t.Fatal(failure)
		}
		reportsEqualJSON(t, serial, rep)
	}
}

func BenchmarkStatPathWide(b *testing.B) {
	root := b.TempDir()
	const count = 50_000
	for i := range count {
		if err := os.WriteFile(filepath.Join(root, fmt.Sprintf("item-%05d", i)), []byte("x"), 0o600); err != nil {
			b.Fatal(err)
		}
	}
	for _, jobs := range []int{1, 4} {
		b.Run(fmt.Sprintf("jobs-%d", jobs), func(b *testing.B) {
			b.ReportAllocs()
			for b.Loop() {
				rep, err := StatPath(root, WalkOptions{Jobs: jobs})
				if err != nil || rep.Bytes != count || rep.Files != count || len(rep.Errors) != 0 {
					b.Fatalf("%+v / %v", rep, err)
				}
			}
		})
	}
}

// 并发上限覆盖读取中及待读取的结果。屏障要求有效名额都能启动，
// 不把串行执行误认为通过并发验证。
func TestDirectoryReaderBudget(t *testing.T) {
	root := t.TempDir()
	const count = maxDirectoryReaders + 2
	for i := range count {
		mustMkdir(t, filepath.Join(root, fmt.Sprintf("dir-%03d", i)))
	}
	for _, jobs := range []int{4, int(^uint(0) >> 1)} {
		limit := min(jobs, maxDirectoryReaders)
		ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
		var active, opened, closed atomic.Int32
		gate := make(chan struct{})
		open := func(path string) (directoryReader, error) {
			if path == root {
				return openDirectory(path)
			}
			if n := active.Add(1); int(n) > limit {
				t.Errorf("打开了 %d 个目录，上限 %d", n, limit)
			}
			if int(opened.Add(1)) == limit {
				close(gate)
			}
			return scriptedDirectory{
				read: func(n int) ([]fs.DirEntry, error) {
					select {
					case <-gate:
						return nil, io.EOF
					case <-ctx.Done():
						return nil, ctx.Err()
					}
				},
				close: func() error { active.Add(-1); closed.Add(1); return nil },
			}, nil
		}
		rep, err := statPath(ctx, root, WalkOptions{Jobs: jobs}, open)
		cancel()
		if err != nil || rep.Dirs != count+1 || active.Load() != 0 || opened.Load() != count || closed.Load() != count {
			t.Fatalf("名额 %d 打开 %d 关闭 %d 活跃 %d 结果 %+v / %v", limit, opened.Load(), closed.Load(), active.Load(), rep, err)
		}
	}
}

func TestDirectoryVisitBudgetOrder(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "a", "nested", "first"), 19)
	writeFile(t, filepath.Join(root, "b", "second"), 29)
	writeFile(t, filepath.Join(root, "c", "third"), 39)
	opts := WalkOptions{Jobs: 4, Follow: true, MaxVisited: 3, MaxDepth: 2}
	open := func(path string) (directoryReader, error) {
		if filepath.Base(path) == "b" || filepath.Base(path) == "c" {
			t.Errorf("预读了超限目录 %s", path)
		}
		return openDirectory(path)
	}
	rep, failure := statPath(t.Context(), root, opts, open)
	if failure != nil || rep.Bytes != 19 || rep.Dirs != 3 || len(rep.Errors) != 2 || rep.Errors[0].Path != filepath.Join(root, "b") || rep.Errors[1].Path != root {
		t.Fatalf("访问上限顺序不稳定：%+v / %v", rep, failure)
	}
}
