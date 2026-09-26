//go:build windows

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func TestFileTimesCtimeIsCreationTime(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "a.txt")
	if err := os.WriteFile(p, []byte("a"), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Date(2021, 3, 4, 5, 6, 7, 0, time.UTC)
	mtime := now.Add(-10 * time.Second)
	atime := now.Add(-20 * time.Second)
	ctime := now.Add(-40 * time.Second)
	if err := trySetFileTimes(p, &ctime, &atime, &mtime); err != nil {
		t.Skipf("SetFileTime 失败，不伪造 CreationTime：%v", err)
	}
	info, err := os.Lstat(p)
	if err != nil {
		t.Fatal(err)
	}
	d, ok := info.Sys().(*syscall.Win32FileAttributeData)
	if !ok {
		t.Fatal("Sys 不是 Win32FileAttributeData")
	}
	wantC := time.Unix(0, d.CreationTime.Nanoseconds()).UTC()
	wantM := time.Unix(0, d.LastWriteTime.Nanoseconds()).UTC()
	mt, _, ct := fileTimes(info)
	if !ct.Equal(wantC) {
		t.Fatalf("ctime 应是 CreationTime %s，得到 %s", wantC, ct)
	}
	if !mt.Equal(wantM) {
		t.Fatalf("mtime 应是 LastWriteTime %s，得到 %s", wantM, mt)
	}
	if ct.Equal(mt) {
		t.Skip("CreationTime 与 LastWriteTime 读回相同，不把二者当成已分开")
	}
}
