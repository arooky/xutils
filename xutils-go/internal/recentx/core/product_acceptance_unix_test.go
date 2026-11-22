//go:build unix

package core

import (
	"context"
	"net"
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func assertOrdinaryUser(t *testing.T) {
	t.Helper()
	t.Logf("Unix uid=%d euid=%d", os.Getuid(), os.Geteuid())
	if os.Geteuid() == 0 {
		t.Fatal("权限负例不能用root")
	}
}
func denyFileRead(t *testing.T, path string) {
	t.Helper()
	if err := os.Chmod(path, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := os.Chmod(path, 0644); err != nil {
			t.Error(err)
		}
	})
}
func makeNonRegular(t *testing.T, root string) {
	t.Helper()
	fifo := filepath.Join(root, "fifo")
	if err := syscall.Mkfifo(fifo, 0600); err != nil {
		t.Fatal(err)
	}
	socket := filepath.Join(root, "socket")
	listener, err := net.Listen("unix", socket)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { listener.Close() })
	if err := os.Symlink("real.txt", filepath.Join(root, "file-link")); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink("absent", filepath.Join(root, "dangling")); err != nil {
		t.Fatal(err)
	}
}
func setProductCreation(t *testing.T, path string, want time.Time) {
	t.Helper()
	t.Log("Unix ctime由内核维护，测试不把它写成CreationTime/birth")
}

func TestCtimeActualMetadataAndWithin(t *testing.T) {
	assertOrdinaryUser(t)
	root := t.TempDir()
	old := filepath.Join(root, "z-old")
	fresh := filepath.Join(root, "a-new")
	now := time.Now().UTC()
	past := now.Add(-48 * time.Hour)
	writeFile(t, old, "合成数据")
	writeFile(t, fresh, "合成数据")
	for _, p := range []string{old, fresh} {
		if err := os.Chtimes(p, past, past); err != nil {
			t.Fatal(err)
		}
	}
	oldInfo, err := os.Lstat(old)
	if err != nil {
		t.Fatal(err)
	}
	_, _, oldCT := fileTimes(oldInfo)
	// 内核可能按粗粒度时钟更新ctime。执行有界真实元数据变更并每次读回；
	// 依据观测到的值判断可区分性，不sleep、不向ctime写入任意时刻。
	var newCT, mt time.Time
	readbacks := make([]string, 0, 4096)
	for attempt := 0; attempt < 4096; attempt++ {
		if err := os.Chmod(fresh, os.FileMode(0600+(attempt%2)*0040)); err != nil {
			t.Fatal(err)
		}
		newInfo, err := os.Lstat(fresh)
		if err != nil {
			t.Fatal(err)
		}
		mt, _, newCT = fileTimes(newInfo)
		readbacks = append(readbacks, FormatMtime(newCT))
		if newCT.After(oldCT) {
			break
		}
	}
	t.Logf("真实chmod/Lstat次数=%d；首读回=%s；末读回=%s", len(readbacks), readbacks[0], readbacks[len(readbacks)-1])
	t.Logf("实际元数据I/O old ctime=%s new ctime=%s mtime=%s（不是birth）", FormatMtime(oldCT), FormatMtime(newCT), FormatMtime(mt))
	out := Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeCtime, Now: newCT})
	if out.ExitCode != 0 || out.Report.Count != 2 {
		t.Fatal(out)
	}
	want := map[string]string{old: FormatMtime(oldCT), fresh: FormatMtime(newCT)}
	for _, f := range out.Report.Files {
		if f.CtimeStamp != want[f.Path] || f.ChosenStamp != want[f.Path] {
			t.Fatal("采集非实际ctime", f, want)
		}
	}
	if newCT.Equal(mt) {
		t.Fatal("设置旧mtime后ctime不应伪装mtime")
	}
	t.Run("区分排序与窗口", func(t *testing.T) {
		if !newCT.After(oldCT) {
			t.Skipf("4096次真实元数据变更仍未产生可区分ctime；old=%s readbacks=%v", FormatMtime(oldCT), readbacks)
		}
		duration := newCT.Sub(oldCT) / 2
		if duration == 0 {
			t.Skip("ctime差不足2ns；已保留读回，精确选择另由纯函数验证")
		}
		out := Scan(context.Background(), ScanRequest{Root: root, TimeField: TimeCtime, WithinDur: duration, Now: newCT})
		if out.ExitCode != 0 || out.Report.Count != 1 || out.Report.Files[0].Path != fresh {
			t.Fatal("实际ctime窗口不符", out.Report)
		}
	})
}
