package core

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestValidateExclude(t *testing.T) {
	if err := ValidateExclude(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空模式：%v", err)
	}
	if err := ValidateExclude("["); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("非法 glob：%v", err)
	}
	if err := ValidateExclude("*.log"); err != nil {
		t.Fatal(err)
	}
}

func TestMatchExcludeSlashAndName(t *testing.T) {
	if !MatchExclude(`sub\worker.log`, "worker.log", []string{"worker.log"}) {
		t.Fatal("裸名应命中任意深度")
	}
	if !MatchExclude(`sub/tmp.log`, "tmp.log", []string{`sub\tmp.log`}) {
		t.Fatal("分隔符应归一")
	}
	if MatchExclude("keep.log", "keep.log", []string{"worker.log"}) {
		t.Fatal("不该排除 keep.log")
	}
}

func TestExpandDirectoryPathOrderAndMerge(t *testing.T) {
	root := t.TempDir()
	sub := filepath.Join(root, "nested")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	a := filepath.Join(root, "a.log")
	z := filepath.Join(sub, "z.log")
	if err := os.WriteFile(a, []byte("2026-07-27T17:30:00Z INFO from-a\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(z, []byte("2026-07-27T17:10:00Z INFO from-z\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	files, errObj := Expand([]string{root}, nil)
	if errObj != nil {
		t.Fatal(errObj)
	}
	if len(files) != 2 {
		t.Fatalf("files=%v", files)
	}
	if slashSep(files[0]) > slashSep(files[1]) {
		t.Fatalf("应按路径序：%v", files)
	}

	out := Scan([]string{root}, nil, Filter{})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Path != root || len(out.Report.Paths) != 1 || out.Report.Paths[0] != root {
		t.Fatalf("paths 应为目录 argv：%+v", out.Report)
	}
	if out.Report.Matched != 2 {
		t.Fatalf("matched=%d", out.Report.Matched)
	}
	if out.Report.Events[0].Message != "from-z" || out.Report.Events[1].Message != "from-a" {
		t.Fatalf("多文件应按时间戳合并：%+v", out.Report.Events)
	}
	if filepath.Base(out.Report.Events[0].Path) != "z.log" {
		t.Fatalf("event.path 应为展开文件：%q", out.Report.Events[0].Path)
	}
	if out.Report.Exclude != nil {
		t.Fatalf("exclude 应为 null：%v", out.Report.Exclude)
	}
}

func TestExpandEmptyDir(t *testing.T) {
	root := t.TempDir()
	out := Scan([]string{root}, nil, Filter{})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Scanned != 0 || out.Report.Matched != 0 || len(out.Report.Events) != 0 {
		t.Fatalf("空目录应为 0 事件：%+v", out.Report)
	}
	if out.Report.Path != root || len(out.Report.Paths) != 1 {
		t.Fatalf("paths=%+v", out.Report)
	}
}

func TestExpandExcludeRootNotApplied(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "keep.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO keep\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := ScanExclude([]string{p}, nil, Filter{}, []string{"keep.log"})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Matched != 1 {
		t.Fatalf("顶层文件不参与 exclude：%+v", out)
	}
}

func TestExpandExcludeRepeatOR(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "keep.log"), []byte("2026-07-27T17:10:00Z INFO keep\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "skip.log"), []byte("2026-07-27T17:11:00Z INFO skip\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "tmp.txt"), []byte("2026-07-27T17:12:00Z INFO tmp\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := ScanExclude([]string{root}, nil, Filter{}, []string{"skip.log", "*.txt"})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Matched != 1 || out.Report.Events[0].Message != "keep" {
		t.Fatalf("OR 排除后应只剩 keep：%+v", out.Report)
	}
	if len(out.Report.Exclude) != 2 {
		t.Fatalf("exclude 回显：%v", out.Report.Exclude)
	}
}

func TestExpandExcludeWindowsSep(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 验收 \\ glob")
	}
	root := t.TempDir()
	sub := filepath.Join(root, "sub")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(sub, "a.log"), []byte("INFO a\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "keep.log"), []byte("INFO keep\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := ScanExclude([]string{root}, nil, Filter{}, []string{`sub\a.log`})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	for _, ev := range out.Report.Events {
		if strings.Contains(slashSep(ev.Path), "/sub/") {
			t.Fatalf("应排除 sub\\a.log：%+v", ev)
		}
	}
}

func TestExpandSkipsDirSymlink(t *testing.T) {
	root := t.TempDir()
	realDir := filepath.Join(root, "real")
	if err := os.Mkdir(realDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(realDir, "hid.log"), []byte("INFO hid\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "top.log"), []byte("INFO top\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "linkdir")
	if err := os.Symlink(realDir, link); err != nil {
		t.Skipf("本机无法创建目录符号链接：%v", err)
	}
	files, errObj := Expand([]string{root}, nil)
	if errObj != nil {
		t.Fatal(errObj)
	}
	sawTop, sawReal, sawLink := false, false, false
	for _, f := range files {
		slash := slashSep(f)
		base := filepath.Base(f)
		if base == "top.log" {
			sawTop = true
		}
		if strings.Contains(slash, "/real/") && base == "hid.log" {
			sawReal = true
		}
		if strings.Contains(slash, "/linkdir/") {
			sawLink = true
		}
	}
	if !sawTop || !sawReal {
		t.Fatalf("应含 top.log 与 real/hid.log：%v", files)
	}
	if sawLink {
		t.Fatalf("不应跟随目录链接进入 linkdir：%v", files)
	}
}

func TestFollowDirDoesNotPickNewFiles(t *testing.T) {
	root := t.TempDir()
	old := filepath.Join(root, "a.log")
	if err := os.WriteFile(old, []byte("2026-07-27T17:10:00Z INFO old\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	created := false
	ctl := FollowCtl{
		Idle: 20 * time.Millisecond,
		Poll: time.Millisecond,
		Now: func() time.Time {
			return cur
		},
		Sleep: func(d time.Duration) {
			if !created {
				created = true
				_ = os.WriteFile(filepath.Join(root, "b.log"), []byte("2026-07-27T17:11:00Z INFO secret-new\n"), 0o644)
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{root}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	for _, ev := range got.Report.Events {
		if ev.Message == "secret-new" || filepath.Base(ev.Path) == "b.log" {
			t.Fatalf("-f 不得自动加入扫描后新文件：%+v", got.Report.Events)
		}
	}
	if got.Report.Matched != 1 || got.Report.Events[0].Message != "old" {
		t.Fatalf("%+v", got.Report)
	}
}

func TestScanSingleFileExcludeNullCompatible(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := Scan([]string{p}, nil, Filter{})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("%+v", out)
	}
	if out.Report.Path != p || out.Report.Events[0].Path != p {
		t.Fatalf("单文件应与 v0.5 形状兼容：%+v", out.Report)
	}
	if out.Report.Exclude != nil {
		t.Fatalf("未指定 exclude 应为 null")
	}
}
