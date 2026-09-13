package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

// 本文件提供 CLI 级测试共用的夹具助手（不 chdir，返回绝对路径），
// 供 os/exec 命令级测试、路径分隔符测试、--follow 优先级/环测试等使用。

// writeFileAbs 在绝对路径写入指定字节数的文件（自动创建父目录）。
func writeFileAbs(t *testing.T, path string, size int) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatalf("MkdirAll(%s): %v", filepath.Dir(path), err)
	}
	if err := os.WriteFile(path, bytes.Repeat([]byte("x"), size), 0o644); err != nil {
		t.Fatalf("WriteFile(%s): %v", path, err)
	}
}

// buildTreeFixture 在临时目录构造与 buildFixtureChdir 一致的已知字节树，返回 tree 的**绝对路径**（不 chdir）。
//
//	tree/{a.txt:500, b.txt:600, sub/c.txt:700, sub/deep/d.txt:800, other/e.txt:2000, empty/}
//	汇总 bytes=4600 files=5 dirs=5。
func buildTreeFixture(t *testing.T) string {
	t.Helper()
	tree := filepath.Join(t.TempDir(), "tree")
	writeFileAbs(t, filepath.Join(tree, "a.txt"), 500)
	writeFileAbs(t, filepath.Join(tree, "b.txt"), 600)
	writeFileAbs(t, filepath.Join(tree, "sub", "c.txt"), 700)
	writeFileAbs(t, filepath.Join(tree, "sub", "deep", "d.txt"), 800)
	writeFileAbs(t, filepath.Join(tree, "other", "e.txt"), 2000)
	if err := os.MkdirAll(filepath.Join(tree, "empty"), 0o755); err != nil {
		t.Fatalf("MkdirAll empty: %v", err)
	}
	return tree
}
