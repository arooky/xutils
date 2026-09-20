package core

import (
	"encoding/json"
	"os"
	"path/filepath"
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
}
