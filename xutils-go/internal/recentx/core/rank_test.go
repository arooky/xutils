package core

import (
	"context"
	"fmt"
	"math/rand/v2"
	"path/filepath"
	"slices"
	"sort"
	"testing"
	"time"
)

// 全量筛选排序作为独立对照，刻意不调用产品排序器。
func fullRank(files []FileEntry, now time.Time, within time.Duration, top int, field string) []FileEntry {
	out := make([]FileEntry, 0, len(files))
	for _, f := range files {
		if within <= 0 || now.Sub(f.TimeOf(field)) <= within {
			out = append(out, f)
		}
	}
	sort.SliceStable(out, func(i, j int) bool {
		a, b := out[i].TimeOf(field), out[j].TimeOf(field)
		if a.Equal(b) {
			return out[i].Path < out[j].Path
		}
		return a.After(b)
	})
	if top > 0 && len(out) > top {
		return out[:top]
	}
	return out
}

func rankFixture(n int, now time.Time) []FileEntry {
	r := rand.New(rand.NewPCG(17, 31))
	stamp := func() time.Time { return now.Add(time.Duration(r.IntN(15)-11) * time.Second) }
	files := make([]FileEntry, n)
	for i, j := range r.Perm(n) {
		files[i] = FileEntry{Path: fmt.Sprintf("%s/%06d.dat", []string{"甲", "a", "Z", "\xff"}[j%4], j), Mtime: stamp(), Atime: stamp(), Ctime: stamp()}
	}
	return files
}

func TestRankDifferential(t *testing.T) {
	now := time.Unix(1700000000, 0)
	files := rankFixture(4096, now)
	original := slices.Clone(files)
	for _, field := range []string{TimeMtime, TimeAtime, TimeCtime} {
		for _, within := range []time.Duration{0, 5 * time.Second} {
			for _, top := range []int{0, 1, 7, 513, MaxTop} {
				want := fullRank(files, now, within, top, field)
				got := SelectRecent(files, now, within, top, field)
				if !slices.Equal(got, want) || !slices.Equal(files, original) {
					t.Fatalf("全量对照或输入不变性失败：%s 窗口 %v 前 %d 项", field, within, top)
				}
			}
		}
	}
}

func TestRankCapacity(t *testing.T) {
	now := time.Unix(1700000000, 0)
	files := rankFixture(65536, now)
	for _, top := range []int{1, 23, MaxTop} {
		rank := newRecentRank(now, 5*time.Second, top, TimeCtime)
		for _, f := range files {
			rank.add(f)
			if len(rank.files) > top || cap(rank.files) > top {
				t.Fatalf("收集过程中超过前 %d 项的容量", top)
			}
		}
		got := rank.finish()
		if len(got) != top || cap(got) > top {
			t.Errorf("前 %d 项的长度 %d、容量 %d", top, len(got), cap(got))
		}
	}
	// 无 top 时也应在遍历时过滤掉过期项。
	if got := SelectRecent(files, now.Add(time.Hour), time.Minute, 0, TimeAtime); got == nil || len(got) != 0 || cap(got) != 0 {
		t.Fatalf("全部过期时应为空数组且不预留候选，长度 %d、容量 %d", len(got), cap(got))
	}
}

func TestScanWideDirectory(t *testing.T) {
	const n = 1024
	root := t.TempDir()
	top := 7
	now := time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC)
	for i := range n {
		name := filepath.Join(root, fmt.Sprintf("%04d.%d", i, i%2))
		writeFile(t, name, "")
		chtimes(t, name, now.Add(-time.Duration(n-1-i)*4*time.Second))
	}
	out := Scan(context.Background(), ScanRequest{Root: root, Top: &top, Now: now, WithinDur: time.Minute, Group: true, ExplicitGroupBy: true, GroupBy: GroupByExtension})
	r := out.Report
	if out.ExitCode != 0 || r.VisitedFiles != n || r.Count != top || len(r.Files) != top || cap(r.Files) > top || len(r.Groups) != 2 {
		t.Fatalf("大目录全局截断错误：%+v，错误 %v", r, out.Err)
	}
	for i, f := range r.Files {
		j := n - 1 - i
		want := filepath.Join(root, fmt.Sprintf("%04d.%d", j, j%2))
		if f.Path != want || r.Groups[i%2].Files[i/2].Path != want {
			t.Fatalf("第 %d 项或分组顺序错误，期望 %q，实际 %+v", i, want, r.Groups)
		}
	}
}

// 相同输入在修改前后实跑，另保留全量排序对照，避免将文件系统 I/O 计入选择算法。
func BenchmarkRank(b *testing.B) {
	now := time.Unix(1700000000, 0)
	files := rankFixture(65536, now)
	for _, tc := range []struct {
		name        string
		selectFiles func([]FileEntry, time.Time, time.Duration, int, string) []FileEntry
	}{{"full", fullRank}, {"product", SelectRecent}} {
		b.Run(tc.name, func(b *testing.B) {
			b.ReportAllocs()
			for b.Loop() {
				if len(tc.selectFiles(files, now, 5*time.Second, 20, TimeMtime)) != 20 {
					b.Fatal("截断错误")
				}
			}
		})
	}
}
