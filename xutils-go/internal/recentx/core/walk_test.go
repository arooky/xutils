package core

import (
	"context"
	"os"
	"path/filepath"
	"runtime"
	"testing"
	"time"
)

func chtimes(t *testing.T, path string, mt time.Time) {
	t.Helper()
	if err := os.Chtimes(path, mt, mt); err != nil {
		t.Fatal(err)
	}
}

func writeFile(t *testing.T, path, body string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

func TestScanEmptyDir(t *testing.T) {
	root := t.TempDir()
	out := Scan(context.Background(), ScanRequest{Root: root})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report == nil || out.Report.Count != 0 || len(out.Report.Files) != 0 {
		t.Fatalf("空目录应 0 条：%+v", out.Report)
	}
}

func TestScanMtimeOrderAndFilters(t *testing.T) {
	root := t.TempDir()
	oldP := filepath.Join(root, "old.txt")
	midP := filepath.Join(root, "sub", "mid.txt")
	newP := filepath.Join(root, "new.txt")
	writeFile(t, oldP, "old")
	writeFile(t, midP, "mid")
	writeFile(t, newP, "new")

	now := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	chtimes(t, oldP, now.Add(-10*time.Second))
	chtimes(t, midP, now.Add(-4*time.Second))
	chtimes(t, newP, now.Add(-1*time.Second))

	out := Scan(context.Background(), ScanRequest{Root: root, Now: now})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Count != 3 {
		t.Fatalf("count=%d files=%+v", out.Report.Count, out.Report.Files)
	}
	if filepath.Base(out.Report.Files[0].Path) != "new.txt" ||
		filepath.Base(out.Report.Files[1].Path) != "mid.txt" ||
		filepath.Base(out.Report.Files[2].Path) != "old.txt" {
		t.Fatalf("顺序：%+v", out.Report.Files)
	}

	top := 1
	out = Scan(context.Background(), ScanRequest{Root: root, Top: &top, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 1 || filepath.Base(out.Report.Files[0].Path) != "new.txt" {
		t.Fatalf("top=1：%+v", out.Report)
	}

	within := "5s"
	dur, err := ParseWithin(within)
	if err != nil {
		t.Fatal(err)
	}
	out = Scan(context.Background(), ScanRequest{Root: root, Within: &within, WithinDur: dur, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("within 5s 应丢掉 old：count=%d files=%+v", out.Report.Count, out.Report.Files)
	}
	for _, f := range out.Report.Files {
		if filepath.Base(f.Path) == "old.txt" {
			t.Fatalf("old.txt 不应命中：%+v", out.Report.Files)
		}
		if f.Stamp == "" {
			t.Fatalf("mtime stamp 为空：%+v", f)
		}
	}
}

func TestScanNotFoundAndNotDir(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "no-such-recentx-path")
	out := Scan(context.Background(), ScanRequest{Root: missing})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("不存在：%+v", out)
	}

	file := filepath.Join(t.TempDir(), "a.txt")
	writeFile(t, file, "x")
	out = Scan(context.Background(), ScanRequest{Root: file})
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeNotADirectory {
		t.Fatalf("文件当根：%+v", out)
	}
}

func TestScanWindowsSlash(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 覆盖 / 与 \\")
	}
	root := t.TempDir()
	p := filepath.Join(root, "x.txt")
	writeFile(t, p, "x")
	slash := filepath.ToSlash(root)
	out := Scan(context.Background(), ScanRequest{Root: slash})
	if out.ExitCode != ExitOK || out.Report.Count != 1 {
		t.Fatalf("斜杠路径：exit=%d report=%+v", out.ExitCode, out.Report)
	}
}

func names(report *RecentReport) []string {
	out := make([]string, 0, len(report.Files))
	for _, f := range report.Files {
		out = append(out, filepath.ToSlash(f.Path))
	}
	return out
}

func containsBase(paths []string, base string) bool {
	for _, p := range paths {
		if filepath.Base(p) == base {
			return true
		}
	}
	return false
}

func TestScanMaxDepth(t *testing.T) {
	root := t.TempDir()
	top := filepath.Join(root, "top.txt")
	mid := filepath.Join(root, "sub", "mid.txt")
	bottom := filepath.Join(root, "sub", "deep", "bottom.txt")
	writeFile(t, top, "top")
	writeFile(t, mid, "mid")
	writeFile(t, bottom, "bottom")

	zero := 0
	out := Scan(context.Background(), ScanRequest{Root: root, MaxDepth: &zero})
	if out.ExitCode != ExitOK || out.Report.Count != 1 || !containsBase(names(out.Report), "top.txt") {
		t.Fatalf("max-depth 0 应仅顶层：%+v", out.Report)
	}
	if containsBase(names(out.Report), "mid.txt") || containsBase(names(out.Report), "bottom.txt") {
		t.Fatalf("max-depth 0 不应含子树：%+v", out.Report.Files)
	}

	one := 1
	out = Scan(context.Background(), ScanRequest{Root: root, MaxDepth: &one})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("max-depth 1 应 2 条：%+v", out.Report)
	}
	if !containsBase(names(out.Report), "top.txt") || !containsBase(names(out.Report), "mid.txt") {
		t.Fatalf("max-depth 1 缺文件：%+v", out.Report.Files)
	}
	if containsBase(names(out.Report), "bottom.txt") {
		t.Fatalf("max-depth 1 不应含 depth 2：%+v", out.Report.Files)
	}

	out = Scan(context.Background(), ScanRequest{Root: root})
	if out.ExitCode != ExitOK || out.Report.Count != 3 {
		t.Fatalf("省略 max-depth 应整树：%+v", out.Report)
	}
	if out.Report.MaxDepth != nil {
		t.Fatalf("省略时应 JSON null：%v", out.Report.MaxDepth)
	}
}

func TestScanExclude(t *testing.T) {
	root := t.TempDir()
	top := filepath.Join(root, "top.txt")
	mid := filepath.Join(root, "sub", "mid.txt")
	note := filepath.Join(root, "sub", "note.md")
	writeFile(t, top, "top")
	writeFile(t, mid, "mid")
	writeFile(t, note, "note")

	out := Scan(context.Background(), ScanRequest{Root: root, Exclude: []string{"sub"}})
	if out.ExitCode != ExitOK || out.Report.Count != 1 || !containsBase(names(out.Report), "top.txt") {
		t.Fatalf("exclude sub：%+v", out.Report)
	}

	out = Scan(context.Background(), ScanRequest{Root: root, Exclude: []string{"*.md"}})
	if out.ExitCode != ExitOK || containsBase(names(out.Report), "note.md") {
		t.Fatalf("exclude *.md 仍含 md：%+v", out.Report.Files)
	}
	if out.Report.Count != 2 {
		t.Fatalf("exclude *.md 应剩 2 个 txt：%+v", out.Report)
	}

	out = Scan(context.Background(), ScanRequest{Root: root, Exclude: []string{"sub", "*.md"}})
	if out.ExitCode != ExitOK || out.Report.Count != 1 {
		t.Fatalf("多 exclude OR：%+v", out.Report)
	}

	zero := 0
	out = Scan(context.Background(), ScanRequest{Root: root, MaxDepth: &zero, Exclude: []string{"top.txt"}})
	if out.ExitCode != ExitOK || out.Report.Count != 0 {
		t.Fatalf("exclude 先于深度：%+v", out.Report)
	}
}
