package core

import (
	"context"
	"os"
	"path/filepath"
	"runtime"
	"testing"
	"time"
)

func timesMatch(path string, wantM, wantA, wantC *time.Time) bool {
	info, err := os.Lstat(path)
	if err != nil {
		return false
	}
	mt, at, ct := fileTimes(info)
	ok := func(got time.Time, want *time.Time) bool {
		if want == nil {
			return true
		}
		d := got.Sub(want.UTC())
		if d < 0 {
			d = -d
		}
		return d <= 2*time.Second
	}
	return ok(mt, wantM) && ok(at, wantA) && ok(ct, wantC)
}

func TestScanAtimeOrderAndWithin(t *testing.T) {
	root := t.TempDir()
	oldA := filepath.Join(root, "old-atime.txt")
	newA := filepath.Join(root, "new-atime.txt")
	writeFile(t, oldA, "old-a")
	writeFile(t, newA, "new-a")

	now := time.Now().UTC().Truncate(time.Second)
	mtimeNew := now.Add(-2 * time.Second)
	mtimeOld := now.Add(-8 * time.Second)
	atimeOld := now.Add(-10 * time.Second)
	atimeNew := now.Add(-2 * time.Second)

	// mtime 顺序与 atime 相反：old-atime 的 mtime 更新。
	if !trySetAtimeMtime(oldA, atimeOld, mtimeNew) || !trySetAtimeMtime(newA, atimeNew, mtimeOld) {
		t.Skip("无法用 SetFileTime/UtimesNano 造出可区分的 atime（Windows 可能关闭 LastAccessTime）")
	}

	out := Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeMtime, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("mtime 扫描：%+v", out)
	}
	if filepath.Base(out.Report.Files[0].Path) != "old-atime.txt" {
		t.Fatalf("mtime 最新应是 old-atime.txt：%+v", out.Report.Files)
	}
	if out.Report.TimeField != TimeMtime || out.Report.Files[0].AtimeStamp != "" {
		t.Fatalf("缺省不应带 atime 字段：%+v", out.Report.Files[0])
	}

	out = Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeAtime, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("atime 扫描：%+v", out)
	}
	if filepath.Base(out.Report.Files[0].Path) != "new-atime.txt" {
		t.Fatalf("atime 最新应是 new-atime.txt：%+v", out.Report.Files)
	}
	if out.Report.TimeField != TimeAtime || out.Report.Files[0].AtimeStamp == "" || out.Report.Files[0].Stamp == "" {
		t.Fatalf("atime 条应有 mtime+atime：%+v", out.Report.Files[0])
	}
	if out.Report.Files[0].ChosenStamp != out.Report.Files[0].AtimeStamp {
		t.Fatalf("人类轨应选用 atime：%+v", out.Report.Files[0])
	}

	within := "5s"
	dur, err := ParseWithin(within)
	if err != nil {
		t.Fatal(err)
	}
	out = Scan(context.Background(), ScanRequest{
		Root: root, TimeField: TimeAtime, Within: &within, WithinDur: dur, Now: now,
	})
	if out.ExitCode != ExitOK || out.Report.Count != 1 || filepath.Base(out.Report.Files[0].Path) != "new-atime.txt" {
		t.Fatalf("within 应跟 atime 丢掉 old-atime：%+v", out.Report)
	}
}

func TestScanGroupByAtime(t *testing.T) {
	root := t.TempDir()
	srcNew := filepath.Join(root, "src", "hot.txt")
	docOld := filepath.Join(root, "docs", "cold.txt")
	writeFile(t, srcNew, "s")
	writeFile(t, docOld, "d")

	now := time.Now().UTC().Truncate(time.Second)
	if !trySetAtimeMtime(srcNew, now.Add(-2*time.Second), now.Add(-8*time.Second)) ||
		!trySetAtimeMtime(docOld, now.Add(-10*time.Second), now.Add(-2*time.Second)) {
		t.Skip("无法为 --group + atime 造出可区分时戳")
	}

	out := Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeAtime, Group: true, Now: now})
	if out.ExitCode != ExitOK || !out.Report.Group || len(out.Report.Groups) != 2 {
		t.Fatalf("group+atime：%+v", out.Report)
	}
	if filepath.Base(out.Report.Groups[0].Dir) != "src" {
		t.Fatalf("atime 最新在 src，第一组应为 src：%+v", out.Report.Groups)
	}
}

func TestScanCtimeOrder(t *testing.T) {
	root := t.TempDir()
	older := filepath.Join(root, "older-ctime.txt")
	newer := filepath.Join(root, "newer-ctime.txt")
	writeFile(t, older, "o")
	writeFile(t, newer, "n")

	now := time.Now().UTC().Truncate(time.Second)
	ctimeOld := now.Add(-10 * time.Second)
	ctimeNew := now.Add(-2 * time.Second)
	mtimeNew := now.Add(-2 * time.Second)
	mtimeOld := now.Add(-8 * time.Second)

	if !trySetAtimeMtime(older, mtimeNew, mtimeNew) || !trySetAtimeMtime(newer, mtimeOld, mtimeOld) {
		t.Skip("无法先写入 mtime 夹具")
	}

	if runtime.GOOS == "windows" {
		if !trySetCtime(older, ctimeOld) || !trySetCtime(newer, ctimeNew) {
			t.Skip("无法用 SetFileTime 写入 CreationTime")
		}
	} else {
		if err := os.Chmod(older, 0o600); err != nil {
			t.Fatal(err)
		}
		time.Sleep(2 * time.Second)
		if err := os.Chmod(newer, 0o600); err != nil {
			t.Fatal(err)
		}
	}

	infoNew, err := os.Lstat(newer)
	if err != nil {
		t.Fatal(err)
	}
	infoOld, err := os.Lstat(older)
	if err != nil {
		t.Fatal(err)
	}
	_, _, ctNew := fileTimes(infoNew)
	_, _, ctOld := fileTimes(infoOld)
	if !ctNew.After(ctOld) {
		t.Skip("读回的 ctime 无法区分（策略或文件系统粒度）")
	}

	out := Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeCtime, Now: now})
	if out.ExitCode != ExitOK || out.Report.Count != 2 {
		t.Fatalf("ctime 扫描：%+v", out)
	}
	if filepath.Base(out.Report.Files[0].Path) != "newer-ctime.txt" {
		t.Fatalf("ctime 最新应是 newer-ctime.txt：%+v", out.Report.Files)
	}
	if out.Report.Files[0].CtimeStamp == "" || out.Report.Files[0].Stamp == "" || out.Report.Files[0].AtimeStamp != "" {
		t.Fatalf("ctime 条应有 mtime+ctime、无 atime：%+v", out.Report.Files[0])
	}
}
