package output

import (
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/core"
)

func TestFormatResult(t *testing.T) {
	mt := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	r := &core.RecentReport{
		Files: []core.FileEntry{
			{Path: "a.txt", Stamp: core.FormatMtime(mt)},
			{Path: "b.txt", Stamp: core.FormatMtime(mt.Add(-time.Second))},
		},
	}
	got := FormatResult(r, false)
	want := core.FormatMtime(mt) + "\ta.txt\n" + core.FormatMtime(mt.Add(-time.Second)) + "\tb.txt"
	if got != want {
		t.Fatalf("default=%q want %q", got, want)
	}
	got = FormatResult(r, true)
	want = "a.txt\nb.txt"
	if got != want {
		t.Fatalf("quiet=%q want %q", got, want)
	}
	if FormatResult(&core.RecentReport{Files: []core.FileEntry{}}, false) != "" {
		t.Fatal("无命中应输出空串")
	}
}

func TestFormatResultGrouped(t *testing.T) {
	mt := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	src := filepath.Join("tree", "src")
	docs := filepath.Join("tree", "docs")
	newer := core.FormatMtime(mt)
	older := core.FormatMtime(mt.Add(-2 * time.Second))
	r := &core.RecentReport{
		Group: true,
		Files: []core.FileEntry{
			{Path: filepath.Join(src, "main.cpp"), Stamp: newer},
			{Path: filepath.Join(docs, "README.md"), Stamp: older},
		},
		Groups: []core.FileGroup{
			{
				Dir:   src,
				Count: 1,
				Files: []core.FileEntry{{Path: filepath.Join(src, "main.cpp"), Stamp: newer}},
			},
			{
				Dir:   docs,
				Count: 1,
				Files: []core.FileEntry{{Path: filepath.Join(docs, "README.md"), Stamp: older}},
			},
		},
	}
	got := FormatResult(r, false)
	want := src + "\n" + newer + "\tmain.cpp\n\n" + docs + "\n" + older + "\tREADME.md"
	if got != want {
		t.Fatalf("grouped=%q want %q", got, want)
	}
	got = FormatResult(r, true)
	want = src + "\nmain.cpp\n\n" + docs + "\nREADME.md"
	if got != want {
		t.Fatalf("grouped quiet=%q want %q", got, want)
	}
	if FormatResult(&core.RecentReport{Group: true, Groups: []core.FileGroup{}}, false) != "" {
		t.Fatal("分组 0 命中应输出空串")
	}
}

func TestFormatResultExtensionGrouped(t *testing.T) {
	mt := time.Date(2026, 10, 22, 12, 0, 0, 0, time.UTC)
	newer := core.FormatMtime(mt)
	older := core.FormatMtime(mt.Add(-2 * time.Second))
	txt := ".txt"
	none := ""
	a := filepath.Join("dirA", "note.txt")
	b := filepath.Join("dirB", "note.txt")
	dot := filepath.Join("dirC", ".gitignore")
	r := &core.RecentReport{
		Group:   true,
		GroupBy: core.GroupByExtension,
		Groups: []core.FileGroup{
			{
				Extension: &txt,
				Count:     2,
				Files: []core.FileEntry{
					{Path: a, Stamp: newer},
					{Path: b, Stamp: older},
				},
			},
			{
				Extension: &none,
				Count:     1,
				Files:     []core.FileEntry{{Path: dot, Stamp: older}},
			},
		},
	}
	got := FormatResult(r, false)
	want := ".txt\n" + newer + "\t" + a + "\n" + older + "\t" + b + "\n\n(no extension)\n" + older + "\t" + dot
	if got != want {
		t.Fatalf("extension grouped=%q want %q", got, want)
	}
	got = FormatResult(r, true)
	want = ".txt\n" + a + "\n" + b + "\n\n(no extension)\n" + dot
	if got != want {
		t.Fatalf("extension quiet=%q want %q", got, want)
	}
}

func TestFormatResultUsesChosenStamp(t *testing.T) {
	mt := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	at := mt.Add(-time.Hour)
	entry := core.FileEntry{
		Path:        "a.txt",
		Stamp:       core.FormatMtime(mt),
		AtimeStamp:  core.FormatMtime(at),
		ChosenStamp: core.FormatMtime(at),
	}
	plain := FormatResult(&core.RecentReport{Files: []core.FileEntry{entry}}, false)
	if strings.Contains(plain, entry.Stamp) || !strings.Contains(plain, entry.AtimeStamp) {
		t.Fatalf("未分组人类轨应展示选用的 atime：%q", plain)
	}
	dir := filepath.Join("tree", "src")
	groupedEntry := entry
	groupedEntry.Path = filepath.Join(dir, "a.txt")
	grouped := FormatResult(&core.RecentReport{
		Group: true,
		Groups: []core.FileGroup{{
			Dir:   dir,
			Count: 1,
			Files: []core.FileEntry{groupedEntry},
		}},
	}, false)
	if strings.Contains(grouped, entry.Stamp) || !strings.Contains(grouped, entry.AtimeStamp) {
		t.Fatalf("分组人类轨应展示选用的 atime：%q", grouped)
	}
}

func TestColorizeNoLoss(t *testing.T) {
	s := FormatError("权限不足")
	if Colorize(s, KindFatal, false) != s {
		t.Fatal("无色时信息不得丢失")
	}
	if !strings.Contains(Colorize(s, KindFatal, true), s) {
		t.Fatal("着色仍须包含原文")
	}
}
