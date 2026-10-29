package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestFormatSnapshotSummary(t *testing.T) {
	s := FormatSnapshot(&core.SnapshotReport{
		File:       "env.json",
		Written:    true,
		PathCount:  2,
		ToolsFound: 1,
		ToolsTotal: 10,
		EnvSet:     3,
		EnvTotal:   16,
		Snapshot:   &core.Document{OS: "windows"},
	}, false)
	for _, want := range []string{"file     env.json", "written  true", "os       windows", "path     2", "tools    1/10 found", "env      3/16 set"} {
		if !strings.Contains(s, want) {
			t.Errorf("缺少 %q，得到 %q", want, s)
		}
	}
}

func TestFormatSnapshotQuietPath(t *testing.T) {
	s := FormatSnapshot(&core.SnapshotReport{File: "env.json"}, true)
	if s != "env.json" {
		t.Fatalf("%q", s)
	}
}

func TestFormatDiffQuietAndColorless(t *testing.T) {
	r := &core.DiffReport{
		Left:      "a.json",
		Right:     "b.json",
		Identical: false,
		Path:      core.PathDiff{Equal: false, Removed: []string{`C:\Old`}, Added: []string{`D:\New`}},
		Tools:     []core.FieldChange{{Name: "gcc", Change: core.ChangeOnlyLeft}},
	}
	s := FormatDiff(r, false)
	if !strings.Contains(s, "identical  false") || !strings.Contains(s, "- C:\\Old") {
		t.Fatalf("%q", s)
	}
	q := FormatDiff(r, true)
	if !strings.Contains(q, "path - C:\\Old") || !strings.Contains(q, "tool gcc") {
		t.Fatalf("quiet=%q", q)
	}
	if FormatDiff(&core.DiffReport{Identical: true}, true) != "" {
		t.Fatal("无差异 quiet 应为空")
	}
	check := FormatCheck(&core.CheckReport{
		Baseline: "env.json",
		Diff:     r,
	}, false)
	if !strings.Contains(check, "baseline   env.json") || !strings.Contains(check, "current    current") || !strings.Contains(check, "identical  false") || !strings.Contains(check, "- C:\\Old") {
		t.Fatalf("check=%q", check)
	}
	if FormatCheck(&core.CheckReport{Baseline: "env.json", Diff: &core.DiffReport{Identical: true}}, true) != "" {
		t.Fatal("check 无差异 quiet 应为空")
	}
	if Colorize("x", KindFatal, false) != "x" {
		t.Fatal("无色不得丢信息")
	}
}
