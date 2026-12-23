package core

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"reflect"
	"sort"
	"sync"
	"testing"
)

func topStat(t *testing.T, path string, opts WalkOptions) *SizeReport {
	t.Helper()
	r, e := StatPath(path, opts)
	if e != nil {
		t.Fatal(e)
	}
	if r.TopFiles == nil {
		t.Fatal("启用后缺少 top_files")
	}
	if r.TopFiles.Entries == nil {
		t.Fatal("entries 必须为非 nil 空数组")
	}
	return r
}

// 纯排名与文件系统 I/O 分开测试：受控指标不依赖卷簇大小或稀疏能力。
func TestTopFiles_RankingBoundedAndExact(t *testing.T) {
	all := []FileEntry{{Path: "z", Bytes: 1<<60 + 1, AllocatedBytes: 2}, {Path: "A", Bytes: 1 << 60, AllocatedBytes: 99}, {Path: "a", Bytes: 1 << 60, AllocatedBytes: 99}, {Path: `p\x`, Bytes: 0, AllocatedBytes: 0}, {Path: "p/x", Bytes: 0, AllocatedBytes: 0}}
	for _, by := range []string{"bytes", "allocated"} {
		want := append([]FileEntry(nil), all...)
		sort.Slice(want, func(i, j int) bool { return fileRanksBefore(want[i], want[j], by) })
		for _, n := range []int{1, 3, 10000} {
			c := newTopFilesCollector(n, by)
			for round := 0; round < 30; round++ {
				// 相同候选只加入一次；先插入较差候选，迫使堆根多次替换。
				if round == 0 {
					for i := len(all) - 1; i >= 0; i-- {
						c.add(all[i])
						if len(c.entries) > n {
							t.Fatal("缓存超过 N")
						}
					}
				}
			}
			got := c.report()
			size := n
			if size > len(all) {
				size = len(all)
			}
			if got.Limit != n || got.RankBy != by || !reflect.DeepEqual(got.Entries, want[:size]) {
				t.Fatalf("%s N%d: %+v want %+v", by, n, got, want[:size])
			}
		}
	}
	if !fileRanksBefore(FileEntry{Path: "A", Bytes: 7}, FileEntry{Path: "a", Bytes: 7}, "bytes") {
		t.Fatal("同值应区分大小写确定性排序")
	}
	if !fileRanksBefore(FileEntry{Path: "p/x"}, FileEntry{Path: `p\x`}, "bytes") {
		t.Fatal("归一相等后按原始路径比较")
	}
	c := newTopFilesCollector(17, "bytes")
	for i := 0; i < 20000; i++ {
		c.add(FileEntry{Path: fmt.Sprint(i), Bytes: int64(i)})
		if len(c.entries) > 17 {
			t.Fatal("大输入缓存无界")
		}
	}
	got := c.report()
	if len(got.Entries) != 17 || got.Entries[0].Bytes != 19999 || got.Entries[16].Bytes != 19983 {
		t.Fatalf("有界替换错误：%+v", got)
	}
}

func TestTopFiles_ConcurrentCollector(t *testing.T) {
	c := newTopFilesCollector(9, "bytes")
	var wg sync.WaitGroup
	for w := 0; w < 4; w++ {
		wg.Add(1)
		go func(w int) {
			defer wg.Done()
			for i := 0; i < 250; i++ {
				n := w*250 + i
				c.add(FileEntry{Path: fmt.Sprint(n), Bytes: int64(n)})
			}
		}(w)
	}
	wg.Wait()
	r := c.report()
	if len(c.entries) > 9 || len(r.Entries) != 9 || r.Entries[0].Bytes != 999 || r.Entries[8].Bytes != 991 {
		t.Fatalf("并发候选丢失：%+v", r)
	}
}

func TestTopFiles_DepthTotalsAndEmpty(t *testing.T) {
	root := buildFixture(t)
	zero := filepath.Join(root, "零 字节.txt")
	writeFile(t, zero, 0)
	for _, jobs := range []int{1, 4} {
		for _, depth := range []int{0, 1, 3} {
			opts := WalkOptions{Jobs: jobs, MaxDepth: depth, Sort: true}
			plain, e := StatPath(root, opts)
			if e != nil {
				t.Fatal(e)
			}
			opts.TopFiles = 10000
			got := topStat(t, root, opts)
			if got.TopFiles.Limit != 10000 || got.TopFiles.RankBy != "bytes" || len(got.TopFiles.Entries) != 6 {
				t.Fatalf("榜单元数据/候选错误 %+v", got.TopFiles)
			}
			entries := got.TopFiles.Entries
			if entries[0].Bytes != 2000 || entries[1].Bytes != 800 || entries[5].Path != zero || entries[5].Bytes != 0 {
				t.Fatalf("深层或零文件丢失：%+v", entries)
			}
			var checkChildren func(*SizeReport)
			checkChildren = func(r *SizeReport) {
				for _, c := range r.Children {
					if c.TopFiles != nil {
						t.Fatal("children 不应递归带榜单")
					}
					checkChildren(c)
				}
			}
			checkChildren(got)
			got.TopFiles = nil
			reportsEqualJSON(t, plain, got)
		}
	}
	empty := topStat(t, filepath.Join(root, "empty"), WalkOptions{TopFiles: 1})
	if len(empty.TopFiles.Entries) != 0 || empty.Bytes != 0 {
		t.Fatalf("空目录错误：%+v", empty)
	}
	single := topStat(t, zero, WalkOptions{TopFiles: 2})
	if len(single.TopFiles.Entries) != 1 || single.TopFiles.Entries[0].Bytes != 0 {
		t.Fatal("零字节顶层普通文件也必须参选")
	}
}

func TestTopFiles_ExcludeAndGuardrail(t *testing.T) {
	root := buildFixture(t)
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, ExcludePatterns: []string{"other", "*.txt"}})
		if len(r.TopFiles.Entries) != 0 || r.Files != 0 {
			t.Fatalf("排除文件不应入榜：%+v", r)
		}
		r = topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true, MaxVisited: 1})
		if len(r.Errors) == 0 || r.Errors[0].Code != CodeMaxVisitedExceeded || len(r.TopFiles.Entries) != 2 || r.Bytes != 1100 {
			t.Fatalf("护栏跳过子树仍入榜或错误丢失：%+v", r)
		}
	}
}

func TestTopFiles_HardlinkOwnershipAndRefill(t *testing.T) {
	root := t.TempDir()
	first := filepath.Join(root, "first")
	second := filepath.Join(root, "second")
	source := filepath.Join(first, "big")
	writeFile(t, source, 1000)
	zero := filepath.Join(first, "zero")
	writeFile(t, zero, 0)
	for _, p := range []string{filepath.Join(first, "z-link"), filepath.Join(first, "a-sub", "link"), filepath.Join(second, "a-shared"), filepath.Join(second, "b-sub", "shared")} {
		mustMkdir(t, filepath.Dir(p))
		if err := os.Link(source, p); err != nil {
			t.Fatalf("本包硬链接夹具创建失败：%v", err)
		}
	}
	if err := os.Link(zero, filepath.Join(first, "zz-zero-link")); err != nil {
		t.Fatal(err)
	}
	// 排名前两名均被前一根占有；仍须递补第二根自己的前两名。
	writeFile(t, filepath.Join(second, "c-own"), 90)
	writeFile(t, filepath.Join(second, "d-sub", "own"), 80)
	writeFile(t, filepath.Join(second, "e-own"), 70)
	run := func(jobs int, dedupe bool) []*SizeReport {
		opts := WalkOptions{TopFiles: 2, Jobs: jobs, MaxDepth: 3, Sort: true, DedupeHardlinks: dedupe, SeenInodes: map[string]struct{}{}, SeenMu: &sync.Mutex{}}
		return []*SizeReport{topStat(t, first, opts), topStat(t, second, opts)}
	}
	baseline := run(1, true)
	if baseline[0].TopFiles.Entries[0].Path != filepath.Join(first, "a-sub", "link") {
		t.Fatalf("首次归属不是 DFS：%+v", baseline[0].TopFiles)
	}
	if len(baseline[0].TopFiles.Entries) != 2 || baseline[0].TopFiles.Entries[1].Path != zero {
		t.Fatalf("零字节首次文件被误认为去重：%+v", baseline[0].TopFiles)
	}
	r := baseline[1]
	if len(r.TopFiles.Entries) != 2 || r.TopFiles.Entries[0].Bytes != 90 || r.TopFiles.Entries[1].Bytes != 80 || r.Bytes != 240 || r.HardlinksDeduped != 2 {
		t.Fatalf("跨根去重后未递补：%+v", r)
	}
	for round := 0; round < 8; round++ {
		parallel := run(4, true)
		for i := range parallel {
			reportsEqualJSON(t, baseline[i], parallel[i])
		}
	}
	duplicated := run(4, false)
	if duplicated[1].Bytes != 2240 || duplicated[1].TopFiles.Entries[0].Bytes != 1000 || duplicated[1].TopFiles.Entries[1].Bytes != 1000 {
		t.Fatal("默认硬链接名字应分别候选")
	}
}

func TestTopFiles_SameTraversalMetadata(t *testing.T) {
	root := t.TempDir()
	file := filepath.Join(root, "only")
	writeFile(t, file, 37)
	calls := 0
	rep := topStat(t, root, WalkOptions{TopFiles: 3, Progress: func(files, dirs, bytes int64) {
		calls++
		if files == 1 {
			if err := os.Remove(file); err != nil {
				t.Fatal(err)
			}
		}
	}})
	if calls != 1 || rep.Bytes != 37 || len(rep.TopFiles.Entries) != 1 || rep.TopFiles.Entries[0].Bytes != 37 {
		t.Fatalf("榜单必须保留同次元数据，不可二次扫描/stat：%+v calls=%d", rep, calls)
	}
	root = buildFixture(t)
	for _, jobs := range []int{1, 4} {
		count := func(n int) int {
			var mu sync.Mutex
			v := 0
			_, e := StatPath(root, WalkOptions{Jobs: jobs, TopFiles: n, Progress: func(_, _, _ int64) { mu.Lock(); v++; mu.Unlock() }})
			if e != nil {
				t.Fatal(e)
			}
			return v
		}
		if count(0) != count(10) {
			t.Fatal("开启排名改变扫描访问次数")
		}
	}
}

func TestTopFiles_RealSparseAndAllocatedRank(t *testing.T) {
	sparse, apparent := makeSparseFile(t)
	root := filepath.Dir(sparse)
	dense := filepath.Join(root, "dense.bin")
	writeFile(t, dense, 128*1024)
	a := topStat(t, root, WalkOptions{TopFiles: 2, TopBy: "bytes", Jobs: 4})
	b := topStat(t, root, WalkOptions{TopFiles: 2, TopBy: "allocated", Jobs: 4})
	if a.TopFiles.Entries[0].Path != sparse || a.TopFiles.Entries[0].Bytes != apparent {
		t.Fatal("逻辑大小榜首应为 sparse")
	}
	sparseEntry := a.TopFiles.Entries[0]
	denseEntry := a.TopFiles.Entries[1]
	if sparseEntry.AllocatedBytes >= denseEntry.AllocatedBytes {
		t.Fatalf("本包稀疏夹具未形成受控占用差异：sparse=%+v dense=%+v", sparseEntry, denseEntry)
	}
	if b.TopFiles.Entries[0].Path != dense {
		t.Fatalf("占用排序未切换：%+v", b.TopFiles)
	}
	a.TopFiles = nil
	b.TopFiles = nil
	reportsEqualJSON(t, a, b)
}

func TestTopFiles_StableTiesAndJobs(t *testing.T) {
	root := t.TempDir()
	for _, name := range []string{"A", "a", "z", "中文 空格", "sub/B", "sub/b"} {
		writeFile(t, filepath.Join(root, filepath.FromSlash(name)), 3)
	}
	var baseline []byte
	for round := 0; round < 8; round++ {
		for _, jobs := range []int{1, 4} {
			r := topStat(t, root, WalkOptions{Jobs: jobs, TopFiles: 4, MaxDepth: 2})
			got, _ := json.Marshal(r)
			if baseline == nil {
				baseline = got
			} else if string(got) != string(baseline) {
				t.Fatalf("完整结果随 goroutine 完成顺序改变：%s vs %s", got, baseline)
			}
		}
	}
}

func TestTopFiles_CompareNormalizedPathBytes(t *testing.T) {
	names := []string{"", "a", "a/", "a\\", "a/b", "a\\b", "a\\/c", "a//c", "a-b", "a0", "a/中文", "a\\中文", "a/\xff"}
	for _, a := range names {
		for _, b := range names {
			x, y := normSep(a), normSep(b)
			want := x < y || x == y && a < b
			if got := fileRanksBefore(FileEntry{Path: a}, FileEntry{Path: b}, "bytes"); got != want {
				t.Fatalf("%q 排在 %q 前：实际 %t，期望 %t", a, b, got, want)
			}
		}
	}
}
