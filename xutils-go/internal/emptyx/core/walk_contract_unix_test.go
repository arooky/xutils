//go:build !windows

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

func TestScanFifoNotEmptyFile(t *testing.T) {
	root := t.TempDir()
	fifo := filepath.Join(root, "pipe")
	if err := syscall.Mkfifo(fifo, 0o644); err != nil {
		t.Skipf("本机无法创建 fifo：%v", err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	if len(out.Report.Items) != 0 {
		t.Fatalf("fifo 不是普通文件，零字节也不应报空；其父目录也不是空目录：%+v", out.Report.Items)
	}
	if _, err := os.Lstat(fifo); err != nil {
		t.Fatalf("扫描不应删除 fifo：%v", err)
	}
}
