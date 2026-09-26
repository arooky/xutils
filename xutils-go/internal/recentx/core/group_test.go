package core

import (
	"path/filepath"
	"testing"
	"time"
)

func TestGroupFilesEmpty(t *testing.T) {
	got := GroupFiles(nil)
	if got == nil || len(got) != 0 {
		t.Fatalf("空输入应 [] 非 nil：%v", got)
	}
	got = GroupFiles([]FileEntry{})
	if got == nil || len(got) != 0 {
		t.Fatalf("空切片应 []：%v", got)
	}
}

func TestGroupFilesByParentOrder(t *testing.T) {
	root := filepath.Join("tree", "src")
	docs := filepath.Join("tree", "docs")
	newer := time.Date(2026, 9, 17, 12, 0, 2, 0, time.UTC)
	older := newer.Add(-2 * time.Second)
	files := []FileEntry{
		{Path: filepath.Join(root, "main.cpp"), Stamp: FormatMtime(newer)},
		{Path: filepath.Join(docs, "README.md"), Stamp: FormatMtime(older)},
		{Path: filepath.Join(root, "util.h"), Stamp: FormatMtime(older.Add(-time.Second))},
	}

	got := GroupFiles(files)
	if len(got) != 2 {
		t.Fatalf("应 2 组：%+v", got)
	}
	if got[0].Dir != root || got[0].Count != 2 || len(got[0].Files) != 2 {
		t.Fatalf("第一组应为 src（最新文件所在）：%+v", got[0])
	}
	if filepath.Base(got[0].Files[0].Path) != "main.cpp" || filepath.Base(got[0].Files[1].Path) != "util.h" {
		t.Fatalf("组内保持输入顺序：%+v", got[0].Files)
	}
	if got[1].Dir != docs || got[1].Count != 1 || filepath.Base(got[1].Files[0].Path) != "README.md" {
		t.Fatalf("第二组应为 docs：%+v", got[1])
	}
}

func TestSelectRecentTopThenGroupIsGlobal(t *testing.T) {
	now := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	files := []FileEntry{
		{Path: filepath.Join("a", "new.txt"), Mtime: now},
		{Path: filepath.Join("a", "mid.txt"), Mtime: now.Add(-time.Second)},
		{Path: filepath.Join("a", "old.txt"), Mtime: now.Add(-2 * time.Second)},
		{Path: filepath.Join("b", "only.txt"), Mtime: now.Add(-3 * time.Second)},
	}
	selected := SelectRecent(files, now, 0, 2, TimeMtime)
	groups := GroupFiles(selected)
	if len(selected) != 2 || len(groups) != 1 || groups[0].Count != 2 {
		t.Fatalf("全局 top=2 应只留 a 组两条，不是每组各取：selected=%+v groups=%+v", selected, groups)
	}
	if filepath.Base(selected[0].Path) != "new.txt" || filepath.Base(selected[1].Path) != "mid.txt" {
		t.Fatalf("应是全局最新两条：%+v", selected)
	}

	all := SelectRecent(files, now, 0, 0, TimeMtime)
	groups = GroupFiles(all)
	seen := map[string]int{}
	sum := 0
	var flat []string
	for _, g := range groups {
		if g.Count != len(g.Files) {
			t.Fatalf("组 count 应等于组内文件数：%+v", g)
		}
		sum += g.Count
		for _, f := range g.Files {
			seen[f.Path]++
			flat = append(flat, f.Path)
		}
	}
	if sum != len(all) || len(flat) != len(all) {
		t.Fatalf("groups 应是 files 的划分：sum=%d files=%d", sum, len(all))
	}
	for i, f := range all {
		if seen[f.Path] != 1 || flat[i] != f.Path {
			t.Fatalf("组内顺序应跟随全局排序：flat=%v all=%+v", flat, all)
		}
	}
	if filepath.Base(groups[0].Dir) != "a" || filepath.Base(groups[1].Dir) != "b" {
		t.Fatalf("组顺序应跟随全局首次出现：%+v", groups)
	}
}

func TestGroupFilesRootFiles(t *testing.T) {
	root := filepath.FromSlash("samples/fixtures/tree")
	f := FileEntry{Path: filepath.Join(root, "notes.txt")}
	got := GroupFiles([]FileEntry{f})
	if len(got) != 1 || got[0].Dir != root || got[0].Count != 1 {
		t.Fatalf("扫描根下直接文件应归到 root：%+v", got)
	}
}
