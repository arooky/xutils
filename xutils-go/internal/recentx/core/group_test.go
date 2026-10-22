package core

import (
	"encoding/json"
	"path/filepath"
	"strings"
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

func TestExtensionKey(t *testing.T) {
	cases := []struct {
		path string
		want string
	}{
		{filepath.Join("dir", "a.tar.gz"), ".gz"},
		{filepath.Join("dir", "File.TXT"), ".txt"},
		{filepath.Join("dir", ".hidden.txt"), ".txt"},
		{filepath.Join("dir", ".gitignore"), ""},
		{filepath.Join("dir", "readme"), ""},
		{filepath.Join("dir", "readme."), ""},
		{filepath.Join("dir", "a.b."), ".b."},
		{"FILE.TAR.GZ", ".gz"},
	}
	for _, c := range cases {
		if got := ExtensionKey(c.path); got != c.want {
			t.Errorf("ExtensionKey(%q)=%q want %q", c.path, got, c.want)
		}
	}
}

func TestParseGroupBy(t *testing.T) {
	got, err := ParseGroupBy(" directory ")
	if err != nil || got != GroupByDirectory {
		t.Fatalf("directory：%q %v", got, err)
	}
	if _, err = ParseGroupBy("extension"); err != nil {
		t.Fatal(err)
	}
	for _, bad := range []string{"", "  ", "EXTENSION", "ext", "dir"} {
		_, err = ParseGroupBy(bad)
		if err == nil || err.Code != CodeInvalidGroupBy {
			t.Fatalf("%q 应 invalid_group_by，得到 %v", bad, err)
		}
	}
}

func TestGroupFilesByExtensionOrderAndTop(t *testing.T) {
	now := time.Date(2026, 10, 22, 12, 0, 0, 0, time.UTC)
	files := []FileEntry{
		{Path: filepath.Join("docs", "new.md"), Mtime: now},
		{Path: filepath.Join("src", "a.TXT"), Mtime: now.Add(-time.Second)},
		{Path: filepath.Join("docs", "old.md"), Mtime: now.Add(-2 * time.Second)},
		{Path: filepath.Join("src", "a.tar.gz"), Mtime: now.Add(-3 * time.Second)},
		{Path: filepath.Join("src", ".gitignore"), Mtime: now.Add(-4 * time.Second)},
	}
	selected := SelectRecent(files, now, 0, 0, TimeMtime)
	groups := GroupFilesBy(selected, GroupByExtension)
	if len(groups) != 4 {
		t.Fatalf("应 4 组：%+v", groups)
	}
	if groups[0].Extension == nil || *groups[0].Extension != ".md" || groups[0].Count != 2 || groups[0].Dir != "" {
		t.Fatalf("首现组应为 .md：%+v", groups[0])
	}
	if filepath.Base(groups[0].Files[0].Path) != "new.md" || filepath.Base(groups[0].Files[1].Path) != "old.md" {
		t.Fatalf("组内应保持原顺序：%+v", groups[0].Files)
	}
	if groups[1].Extension == nil || *groups[1].Extension != ".txt" || groups[1].Count != 1 {
		t.Fatalf("第二组应为 .txt：%+v", groups[1])
	}
	if groups[2].Extension == nil || *groups[2].Extension != ".gz" {
		t.Fatalf("多重后缀应为 .gz：%+v", groups[2])
	}
	if groups[3].Extension == nil || *groups[3].Extension != "" || groups[3].Count != 1 {
		t.Fatalf("点文件应归无扩展：%+v", groups[3])
	}

	topped := SelectRecent(files, now, 0, 2, TimeMtime)
	topGroups := GroupFilesBy(topped, GroupByExtension)
	if len(topped) != 2 || len(topGroups) != 2 || topGroups[0].Count != 1 || topGroups[1].Count != 1 {
		t.Fatalf("全局 top=2 后再分组，不是每组各取：selected=%+v groups=%+v", topped, topGroups)
	}
	if *topGroups[0].Extension != ".md" || *topGroups[1].Extension != ".txt" {
		t.Fatalf("top 后首现顺序应为 .md 然后 .txt：%+v", topGroups)
	}
}

func TestGroupJSONShape(t *testing.T) {
	dirGroups := GroupFiles([]FileEntry{{Path: filepath.Join("src", "a.txt")}})
	raw, err := json.Marshal(dirGroups)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(raw), "extension") || strings.Contains(string(raw), "group_by") {
		t.Fatalf("目录组 JSON 不得含 extension：%s", raw)
	}
	if !strings.Contains(string(raw), `"dir"`) {
		t.Fatalf("目录组应含 dir：%s", raw)
	}

	extGroups := GroupFilesBy([]FileEntry{{Path: filepath.Join("src", ".gitignore")}}, GroupByExtension)
	raw, err = json.Marshal(extGroups)
	if err != nil {
		t.Fatal(err)
	}
	text := string(raw)
	if strings.Contains(text, `"dir"`) {
		t.Fatalf("扩展名组不得含 dir：%s", text)
	}
	if !strings.Contains(text, `"extension":""`) {
		t.Fatalf("无扩展应明确为空字符串：%s", text)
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
