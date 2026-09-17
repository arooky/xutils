package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/emptyx/core"
)

func TestFormatResult(t *testing.T) {
	r := &core.EmptyReport{
		Items: []core.Item{
			{Path: "empty", Kind: core.KindDir},
			{Path: "z.txt", Kind: core.KindFile},
		},
	}
	got := FormatResult(r, false)
	want := "dir\tempty\nfile\tz.txt"
	if got != want {
		t.Fatalf("default=%q want %q", got, want)
	}
	got = FormatResult(r, true)
	want = "empty\nz.txt"
	if got != want {
		t.Fatalf("quiet=%q want %q", got, want)
	}
	if FormatResult(&core.EmptyReport{Items: []core.Item{}}, false) != "" {
		t.Fatal("无空项应输出空串")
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
