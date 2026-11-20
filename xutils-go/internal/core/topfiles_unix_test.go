//go:build !windows

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

func TestTopFiles_UnixRegularLinksFIFOAndControlPaths(t *testing.T) {
	root := t.TempDir()
	name := "中文 空格\nTAB\tESC\x1b"
	path := filepath.Join(root, name)
	writeFile(t, path, 11)
	link := filepath.Join(root, "file-link")
	if err := os.Symlink(path, link); err != nil {
		t.Fatal(err)
	}
	if err := syscall.Mkfifo(filepath.Join(root, "fifo"), 0o600); err != nil {
		t.Fatal(err)
	}
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs})
		if len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Path != path {
			t.Fatalf("只能候选普通文件（不打开 FIFO）：%+v", r.TopFiles)
		}
		r = topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true})
		if len(r.TopFiles.Entries) != 2 {
			t.Fatal("-L 后文件链接应参加")
		}
		r = topStat(t, link, WalkOptions{TopFiles: 10, Jobs: jobs})
		if len(r.TopFiles.Entries) != 0 {
			t.Fatal("默认顶层 symlink 本身不参选")
		}
		r = topStat(t, link, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true})
		if len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Path != link || r.TopFiles.Entries[0].Bytes != 11 {
			t.Fatal("顶层 -L 文件链接应保留访问路径")
		}
		r = topStat(t, filepath.Join(root, "fifo"), WalkOptions{TopFiles: 10, Jobs: jobs})
		if len(r.TopFiles.Entries) != 0 {
			t.Fatal("顶层 FIFO 不应参选")
		}
	}
}

func TestTopFiles_UnixPermissionPartial(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("本包权限验收必须使用普通用户")
	}
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "good"), 5)
	locked := filepath.Join(root, "locked")
	writeFile(t, filepath.Join(locked, "big"), 1000)
	if err := os.Chmod(locked, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 5, Jobs: jobs})
		if len(r.Errors) != 1 || r.Errors[0].Code != CodePermissionDenied || len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Bytes != 5 || r.Bytes != 5 {
			t.Fatalf("错误跳过项不得入榜，保留已统计部分：%+v", r)
		}
	}
}

func TestTopFiles_UnixCrossDeviceSkip(t *testing.T) {
	root := t.TempDir()
	device, err := deviceID(root)
	if err != nil {
		t.Fatal(err)
	}
	external, err := os.MkdirTemp("/dev/shm", "sizex-topfiles-")
	if err != nil {
		t.Skipf("平台缺少可用第二文件系统：%v；同设备及排名排除仍有其他必需用例", err)
	}
	t.Cleanup(func() { _ = os.Remove(filepath.Join(external, "big")); _ = os.Remove(external) })
	other, err := deviceID(external)
	if err != nil {
		t.Fatal(err)
	}
	if other == device {
		t.Skip("/dev/shm 与临时目录同设备，无法构造真实跨设备夹具")
	}
	writeFile(t, filepath.Join(external, "big"), 999)
	writeFile(t, filepath.Join(root, "own"), 5)
	link := filepath.Join(root, "mounted")
	if err := os.Symlink(external, link); err != nil {
		t.Fatal(err)
	}
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true, OneFileSystem: true})
		if len(r.TopFiles.Entries) != 1 || r.Bytes != 5 {
			t.Fatalf("跨设备跳过项入榜：%+v", r)
		}
		r = topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true})
		if len(r.TopFiles.Entries) != 2 || r.TopFiles.Entries[0].Bytes != 999 {
			t.Fatal("未加 -x 应跟随第二设备")
		}
	}
}
