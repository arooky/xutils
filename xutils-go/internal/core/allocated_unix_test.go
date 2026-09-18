//go:build !windows

package core

import (
	"os"
	"path/filepath"
	"testing"
)

// makeSparseFile 用 truncate 打出 1 MiB 逻辑大小、开头只写 4 字节的空洞文件（Unix 常见 FS 支持稀疏）。
func makeSparseFile(t *testing.T) (path string, apparent int64) {
	t.Helper()
	dir := t.TempDir()
	path = filepath.Join(dir, "sparse.bin")
	f, err := os.Create(path)
	if err != nil {
		t.Fatalf("Create: %v", err)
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
