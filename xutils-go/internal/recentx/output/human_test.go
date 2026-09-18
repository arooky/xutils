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

func TestColorizeNoLoss(t *testing.T) {
	s := FormatError("权限不足")
	if Colorize(s, KindFatal, false) != s {
		t.Fatal("无色时信息不得丢失")
	}
	if !strings.Contains(Colorize(s, KindFatal, true), s) {
		t.Fatal("着色仍须包含原文")
	}
}
