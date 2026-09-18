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

func TestGroupFilesRootFiles(t *testing.T) {
	root := filepath.FromSlash("samples/fixtures/tree")
	f := FileEntry{Path: filepath.Join(root, "notes.txt")}
	got := GroupFiles([]FileEntry{f})
	if len(got) != 1 || got[0].Dir != root || got[0].Count != 1 {
		t.Fatalf("扫描根下直接文件应归到 root：%+v", got)
	}
}
