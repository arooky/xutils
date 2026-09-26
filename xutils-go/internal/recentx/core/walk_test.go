package core

import (
	"context"
	"os"
	"os/exec"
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
	if out.Report.Group || out.Report.Groups != nil {
		t.Fatalf("缺省 groups 应为 null：%+v", out.Report)
	}

	out = Scan(context.Background(), ScanRequest{Root: root, Group: true})
	if out.ExitCode != ExitOK || !out.Report.Group || out.Report.Groups == nil || len(out.Report.Groups) != 0 {
		t.Fatalf("空目录 --group 时 groups 应为 []：%+v", out.Report)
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

func TestScanGroupAfterFilters(t *testing.T) {
	root := t.TempDir()
	srcNew := filepath.Join(root, "src", "new.txt")
	srcOld := filepath.Join(root, "src", "old.txt")
	doc := filepath.Join(root, "docs", "note.md")
	deep := filepath.Join(root, "src", "nested", "deep.txt")
	writeFile(t, srcNew, "n")
	writeFile(t, srcOld, "o")
	writeFile(t, doc, "d")
	writeFile(t, deep, "x")

	now := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	chtimes(t, srcNew, now.Add(-1*time.Second))
	chtimes(t, doc, now.Add(-4*time.Second))
	chtimes(t, srcOld, now.Add(-7*time.Second))
	chtimes(t, deep, now.Add(-10*time.Second))

	out := Scan(context.Background(), ScanRequest{Root: root, Now: now})
	if out.Report.Group || out.Report.Groups != nil {
		t.Fatalf("缺省不分组：%+v", out.Report)
	}

	out = Scan(context.Background(), ScanRequest{Root: root, Group: true, Now: now})
	if out.ExitCode != ExitOK || !out.Report.Group || len(out.Report.Groups) < 2 {
		t.Fatalf("group 应至少 src/docs：%+v", out.Report)
	}
	if out.Report.Count != 4 {
		t.Fatalf("分组不改变 count：%+v", out.Report)
	}
	if filepath.Base(out.Report.Groups[0].Dir) != "src" {
		t.Fatalf("最新在 src，第一组应为 src：%+v", out.Report.Groups)
	}

	top := 2
	out = Scan(context.Background(), ScanRequest{Root: root, Group: true, Top: &top, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("全局 top=2：%+v", out.Report)
	}
	grouped := 0
	for _, g := range out.Report.Groups {
		grouped += g.Count
	}
	if grouped != 2 {
		t.Fatalf("top 后再分组不是每组各 top：%+v", out.Report.Groups)
	}

	one := 1
	out = Scan(context.Background(), ScanRequest{Root: root, Group: true, MaxDepth: &one, Now: now})
	if containsBase(names(out.Report), "deep.txt") {
		t.Fatalf("max-depth 1 不应含 nested：%+v", out.Report.Files)
	}
	if out.Report.Count != 3 {
		t.Fatalf("max-depth 1 再分组应 3 条：%+v", out.Report)
	}

	out = Scan(context.Background(), ScanRequest{Root: root, Group: true, Exclude: []string{"docs"}, Now: now})
	for _, g := range out.Report.Groups {
		if filepath.Base(g.Dir) == "docs" {
			t.Fatalf("exclude 先于分组：%+v", out.Report.Groups)
		}
	}
}

func TestScanWithinExactBoundaryAndFrozenNow(t *testing.T) {
	root := t.TempDir()
	edge := filepath.Join(root, "edge.txt")
	older := filepath.Join(root, "older.txt")
	future := filepath.Join(root, "future.txt")
	writeFile(t, edge, "edge")
	writeFile(t, older, "older")
	writeFile(t, future, "future")

	now := time.Date(2020, 1, 2, 3, 4, 5, 0, time.UTC)
	within := 4 * time.Second
	want := map[string]time.Time{
		edge:   now.Add(-within),
		older:  now.Add(-within - 2*time.Second),
		future: now.Add(2 * time.Second),
	}
	for path, ts := range want {
		chtimes(t, path, ts)
	}
	readBack := map[string]time.Time{}
	for path, ts := range want {
		got, ok := readMtime(t, path)
		if !ok || !got.Equal(ts) {
			t.Skipf("无法把 %s 的 mtime 设成 %s，读回 %s；不把近似值当成边界通过", filepath.Base(path), ts.Format(time.RFC3339Nano), got.Format(time.RFC3339Nano))
		}
		readBack[path] = got
	}

	literal := "4s"
	out := Scan(context.Background(), ScanRequest{
		Root: root, Within: &literal, WithinDur: within, Now: now,
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	gotNames := map[string]string{}
	for _, f := range out.Report.Files {
		gotNames[filepath.Base(f.Path)] = f.Stamp
	}
	if _, ok := gotNames["older.txt"]; ok {
		t.Fatalf("边界外的 older 应丢掉：%+v", out.Report.Files)
	}
	for _, base := range []string{"edge.txt", "future.txt"} {
		stamp, ok := gotNames[base]
		if !ok {
			t.Fatalf("应保留 %s：%+v", base, out.Report.Files)
		}
		var path string
		switch base {
		case "edge.txt":
			path = edge
		default:
			path = future
		}
		if stamp != FormatMtime(readBack[path]) {
			t.Fatalf("%s 展示 %s 应等于读回 %s", base, stamp, FormatMtime(readBack[path]))
		}
	}
	if len(out.Report.Files) != 2 || filepath.Base(out.Report.Files[0].Path) != "future.txt" {
		t.Fatalf("未来文件应排在边界文件之前：%+v", out.Report.Files)
	}
}

func TestScanSkipsLinks(t *testing.T) {
	root := t.TempDir()
	outside := t.TempDir()
	writeFile(t, filepath.Join(root, "real.txt"), "real")
	writeFile(t, filepath.Join(outside, "secret-via-link.txt"), "secret")
	link := filepath.Join(root, "linked")
	if !makeDirLink(t, link, outside) {
		t.Skip("当前环境无法构造目录链接，不把跟随链接当成通过")
	}
	fileLink := filepath.Join(root, "real.link")
	if err := os.Symlink(filepath.Join(root, "real.txt"), fileLink); err != nil {
		t.Logf("无法构造文件符号链接（%v），只验证目录链接", err)
	}

	out := Scan(context.Background(), ScanRequest{Root: root})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	listed := names(out.Report)
	if !containsBase(listed, "real.txt") {
		t.Fatalf("应列出普通文件：%+v", out.Report.Files)
	}
	for _, base := range []string{"secret-via-link.txt", "linked", "real.link"} {
		if containsBase(listed, base) {
			t.Fatalf("不应跟随链接或把 %s 列入：%+v", base, out.Report.Files)
		}
	}

	top := Scan(context.Background(), ScanRequest{Root: link})
	if top.ExitCode != ExitInvalidInput || top.Err == nil || top.Err.Code != CodeNotADirectory || top.Report != nil {
		t.Fatalf("顶层链接应是 not_a_directory：%+v", top)
	}
}

func TestScanDeepDenialIsPartial(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "ok.txt"), "ok")
	locked := filepath.Join(root, "locked")
	writeFile(t, filepath.Join(locked, "secret.txt"), "no")
	if !tryDenyList(t, locked) {
		t.Skip("当前平台无法禁止列出子目录，不伪造部分失败")
	}
	out := Scan(context.Background(), ScanRequest{Root: root})
	if out.ExitCode != ExitPartial || out.Report == nil || out.Err == nil || out.Err.Code != CodePartialFailure {
		t.Fatalf("深层失败应为部分失败：exit=%d report=%+v err=%v", out.ExitCode, out.Report, out.Err)
	}
	listed := names(out.Report)
	if !containsBase(listed, "ok.txt") || containsBase(listed, "secret.txt") {
		t.Fatalf("应保留可访问文件并跳过无权限子树：%+v errors=%+v", out.Report.Files, out.Report.Errors)
	}
	if len(out.Report.Errors) == 0 || out.Report.Errors[0].Code != CodePermissionDenied {
		t.Fatalf("应记录 permission_denied：%+v", out.Report.Errors)
	}
}

func TestScanTopListDenial(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "a.txt"), "a")
	if !tryDenyList(t, root) {
		t.Skip("当前平台无法禁止列出顶层目录，不伪造顶层权限失败")
	}
	out := Scan(context.Background(), ScanRequest{Root: root})
	if out.ExitCode != ExitPermission || out.Report != nil || out.Err == nil || out.Err.Code != CodePermissionDenied {
		t.Fatalf("顶层无法列出应是权限不足且无 result：exit=%d report=%+v err=%v", out.ExitCode, out.Report, out.Err)
	}
}

func readMtime(t *testing.T, path string) (time.Time, bool) {
	t.Helper()
	info, err := os.Lstat(path)
	if err != nil {
		return time.Time{}, false
	}
	mt, _, _ := fileTimes(info)
	return mt, true
}

func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	abs, err := filepath.Abs(target)
	if err != nil {
		t.Logf("绝对路径：%v", err)
		return false
	}
	if runtime.GOOS == "windows" {
		cmd := exec.Command("cmd", "/c", "mklink", "/J", link, abs)
		if out, err := cmd.CombinedOutput(); err != nil {
			t.Logf("创建 junction 失败（%v）：%s", err, out)
			return false
		}
	} else if err := os.Symlink(abs, link); err != nil {
		t.Logf("创建符号链接失败：%v", err)
		return false
	}
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
