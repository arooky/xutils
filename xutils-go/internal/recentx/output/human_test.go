package output

import (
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

func TestColorizeNoLoss(t *testing.T) {
	s := FormatError("权限不足")
	if Colorize(s, KindFatal, false) != s {
		t.Fatal("无色时信息不得丢失")
	}
	if !strings.Contains(Colorize(s, KindFatal, true), s) {
		t.Fatal("着色仍须包含原文")
	}
}
