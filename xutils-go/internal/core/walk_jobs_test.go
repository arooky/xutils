package core

import (
	"encoding/json"
	"os"
	"path/filepath"
	"sync"
	"testing"
)

func reportsEqualJSON(t *testing.T, a, b *SizeReport) {
	t.Helper()
	ja, err := json.Marshal(a)
	if err != nil {
		t.Fatalf("marshal a: %v", err)
	}
	jb, err := json.Marshal(b)
	if err != nil {
		t.Fatalf("marshal b: %v", err)
	}
	if string(ja) != string(jb) {
		t.Errorf("SizeReport JSON 不相等：\njobs1=%s\njobs4=%s", ja, jb)
	}
}

func TestWorkerSlots(t *testing.T) {
	if (&walkState{jobs: 1}).tryWorker() {
		t.Fatal("串行遍历不应占用额外名额")
	}
	st := &walkState{jobs: 4, workers: make(chan struct{}, 3)}
	for range 3 {
		if !st.tryWorker() {
			t.Fatal("未达上限应能占用名额")
		}
	}
	if st.tryWorker() {
		t.Fatal("三个子任务加当前任务已达上限")
	}
	st.releaseWorker()
	if !st.tryWorker() || st.tryWorker() {
		t.Fatal("只应重新获得已归还的一个名额")
	}
}

// TestStatPath_Jobs1EqualsJobs4 同一夹具并行与串行结果必须一致（文档 §5.11）。
func TestStatPath_Jobs1EqualsJobs4(t *testing.T) {
	tree := buildFixture(t)
	r1, e1 := StatPath(tree, WalkOptions{Jobs: 1, MaxDepth: 2, Sort: true})
	r4, e4 := StatPath(tree, WalkOptions{Jobs: 4, MaxDepth: 2, Sort: true})
	if e1 != nil || e4 != nil {
		t.Fatalf("StatPath：%v / %v", e1, e4)
	}
	reportsEqualJSON(t, r1, r4)
}

func TestStatPath_Jobs1EqualsOmittedJobs(t *testing.T) {
	tree := buildFixture(t)
	r0, e0 := StatPath(tree, WalkOptions{})
	r1, e1 := StatPath(tree, WalkOptions{Jobs: 1})
	if e0 != nil || e1 != nil {
		t.Fatalf("StatPath：%v / %v", e0, e1)
	}
	reportsEqualJSON(t, r0, r1)
}

func TestStatPath_JobsExcludeMatchesSerial(t *testing.T) {
	tree := buildFixture(t)
	opts1 := WalkOptions{Jobs: 1, ExcludePatterns: []string{"sub"}, MaxDepth: 1}
	opts4 := WalkOptions{Jobs: 4, ExcludePatterns: []string{"sub"}, MaxDepth: 1}
	r1, e1 := StatPath(tree, opts1)
	r4, e4 := StatPath(tree, opts4)
	if e1 != nil || e4 != nil {
		t.Fatalf("StatPath：%v / %v", e1, e4)
	}
	reportsEqualJSON(t, r1, r4)
}

// TestStatPath_JobsDedupeRace 宽树硬链接在 --jobs 4 下只计一份体积（go test -race 覆盖锁）。
func TestStatPath_JobsDedupeRace(t *testing.T) {
	root := t.TempDir()
	orig := filepath.Join(root, "orig.txt")
	writeFile(t, orig, 200)

	const n = 16
	for i := 0; i < n; i++ {
		dir := filepath.Join(root, filepath.Join("w", string(rune('a'+i%26))+string(rune('0'+i/26))))
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
		link := filepath.Join(dir, "hl.txt")
		if err := os.Link(orig, link); err != nil {
			t.Skipf("平台/文件系统不支持硬链接，跳过：%v", err)
		}
	}

	for round := 0; round < 8; round++ {
		rep, e := StatPath(root, WalkOptions{DedupeHardlinks: true, Jobs: 4})
		if e != nil {
			t.Fatalf("round %d：%v", round, e)
		}
		// orig + n 个硬链接名字 = n+1 个目录项；体积只计 200。
		if rep.Bytes != 200 {
			t.Fatalf("round %d Bytes = %d, 期望 200（重复累计）", round, rep.Bytes)
		}
		if rep.Files != int64(n+1) {
			t.Fatalf("round %d Files = %d, 期望 %d", round, rep.Files, n+1)
		}
		if rep.HardlinksDeduped != int64(n) {
			t.Fatalf("round %d HardlinksDeduped = %d, 期望 %d", round, rep.HardlinksDeduped, n)
		}
	}

	serial, e := StatPath(root, WalkOptions{DedupeHardlinks: true, Jobs: 1})
	if e != nil {
		t.Fatal(e)
	}
	parallel, e := StatPath(root, WalkOptions{DedupeHardlinks: true, Jobs: 4})
	if e != nil {
		t.Fatal(e)
	}
	if serial.Bytes != parallel.Bytes || serial.Files != parallel.Files || serial.HardlinksDeduped != parallel.HardlinksDeduped {
		t.Errorf("去重计数应与 --jobs 1 一致：serial=%d/%d/%d parallel=%d/%d/%d",
			serial.Bytes, serial.Files, serial.HardlinksDeduped,
			parallel.Bytes, parallel.Files, parallel.HardlinksDeduped)
	}
	reportsEqualJSON(t, serial, parallel)
}

// TestStatPath_JobsDedupeAttributionStable 验证硬链接首次归属按 ReadDir DFS 序，与 jobs 无关。
func TestStatPath_JobsDedupeAttributionStable(t *testing.T) {
	root := t.TempDir()
	dirA := filepath.Join(root, "a")
	target := filepath.Join(dirA, "target")
	writeFile(t, target, 12)
	for i := 0; i < 50; i++ {
		writeFile(t, filepath.Join(dirA, "e"+string(rune('a'+i%26))+string(rune('0'+i/26))), 0)
	}
	mustHardlink(t, target, filepath.Join(root, "b"))

	opts := func(jobs int) WalkOptions {
		return WalkOptions{DedupeHardlinks: true, MaxDepth: 1, Jobs: jobs, Sort: true}
	}
	base, e := StatPath(root, opts(1))
	if e != nil {
		t.Fatal(e)
	}
	if base.Bytes != 12 || base.HardlinksDeduped != 1 {
		t.Fatalf("根 bytes/deduped = %d/%d, 期望 12/1", base.Bytes, base.HardlinksDeduped)
	}
	for round := 0; round < 6; round++ {
		for _, jobs := range []int{1, 2, 4} {
			got, e := StatPath(root, opts(jobs))
			if e != nil {
				t.Fatalf("round %d jobs %d：%v", round, jobs, e)
			}
			reportsEqualJSON(t, base, got)
		}
	}
}

// TestStatPath_JobsDedupeSiblingAndNested 验证硬链接跨兄弟目录与多级目录时归属仍与串行一致。
func TestStatPath_JobsDedupeSiblingAndNested(t *testing.T) {
	root := t.TempDir()
	left := filepath.Join(root, "left", "f.txt")
	writeFile(t, left, 40)
	mustMkdir(t, filepath.Join(root, "right"))
	mustHardlink(t, left, filepath.Join(root, "right", "f.txt"))

	nested := filepath.Join(root, "deep", "mid", "t.txt")
	writeFile(t, nested, 7)
	mustHardlink(t, nested, filepath.Join(root, "shallow.txt"))

	serial, e := StatPath(root, WalkOptions{DedupeHardlinks: true, Jobs: 1, MaxDepth: 3, Sort: true})
	if e != nil {
		t.Fatal(e)
	}
	parallel, e := StatPath(root, WalkOptions{DedupeHardlinks: true, Jobs: 4, MaxDepth: 3, Sort: true})
	if e != nil {
		t.Fatal(e)
	}
	reportsEqualJSON(t, serial, parallel)
	if serial.Bytes != 47 || serial.HardlinksDeduped != 2 || serial.Files != 4 {
		t.Fatalf("bytes/deduped/files = %d/%d/%d, 期望 47/2/4", serial.Bytes, serial.HardlinksDeduped, serial.Files)
	}
}

// TestStatPath_JobsDedupeSharedAcrossTops 验证 opt-in 去重跨顶层路径共享，files 仍按目录项计。
func TestStatPath_JobsDedupeSharedAcrossTops(t *testing.T) {
	root := t.TempDir()
	a := filepath.Join(root, "a.txt")
	b := filepath.Join(root, "b.txt")
	writeFile(t, a, 25)
	mustHardlink(t, a, b)

	seen := map[string]struct{}{}
	var mu sync.Mutex
	opts := WalkOptions{DedupeHardlinks: true, Jobs: 4, SeenInodes: seen, SeenMu: &mu}
	ra, ea := StatPath(a, opts)
	rb, eb := StatPath(b, opts)
	if ea != nil || eb != nil {
		t.Fatalf("%v / %v", ea, eb)
	}
	if ra.Bytes != 25 || ra.Files != 1 || ra.HardlinksDeduped != 0 {
		t.Fatalf("先见 a：bytes/files/deduped = %d/%d/%d", ra.Bytes, ra.Files, ra.HardlinksDeduped)
	}
	if rb.Bytes != 0 || rb.Files != 1 || rb.HardlinksDeduped != 1 {
		t.Fatalf("后见 b：bytes/files/deduped = %d/%d/%d", rb.Bytes, rb.Files, rb.HardlinksDeduped)
	}

	plain, e := StatPath(root, WalkOptions{Jobs: 4, MaxDepth: 0})
	if e != nil {
		t.Fatal(e)
	}
	if plain.Bytes != 50 || plain.Files != 2 || plain.HardlinksDeduped != 0 {
		t.Fatalf("缺省应重复计数：bytes/files/deduped = %d/%d/%d", plain.Bytes, plain.Files, plain.HardlinksDeduped)
	}
}
