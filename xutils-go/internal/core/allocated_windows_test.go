//go:build windows

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

// FSCTL_SET_SPARSE：把文件标为稀疏，随后 Truncate 才打洞（文档 §5.2 / §8.3）。
const fsctlSetSparse = 0x000900C4

// makeSparseFile 在 NTFS 上创建 1 MiB 逻辑大小、开头只写 4 字节的稀疏文件。
func makeSparseFile(t *testing.T) (path string, apparent int64) {
	t.Helper()
	dir := t.TempDir()
	path = filepath.Join(dir, "sparse.bin")
	f, err := os.Create(path)
	if err != nil {
		t.Fatalf("Create: %v", err)
	}
	var returned uint32
	if err := syscall.DeviceIoControl(syscall.Handle(f.Fd()), fsctlSetSparse, nil, 0, nil, 0, &returned, nil); err != nil {
		_ = f.Close()
		t.Skipf("FSCTL_SET_SPARSE 失败（卷可能不支持稀疏）：%v", err)
	}
	const hole int64 = 1 << 20
	if err := f.Truncate(hole); err != nil {
		_ = f.Close()
		t.Fatalf("Truncate: %v", err)
	}
	if _, err := f.WriteAt([]byte("head"), 0); err != nil {
		_ = f.Close()
		t.Fatalf("WriteAt: %v", err)
	}
	if err := f.Close(); err != nil {
		t.Fatalf("Close: %v", err)
	}
	return path, hole
}
