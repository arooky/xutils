package core

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

// buildFixture 在临时目录构造一棵**字节数已知**的目录树，保证跨平台确定性
// （apparent size = 文件内容字节，与磁盘簇无关，故各平台一致）。
//
//	tree/
//	  a.txt        500
//	  b.txt        600
//	  sub/c.txt    700
//	  sub/deep/d.txt 800
//	  other/e.txt  2000
//	  empty/       (空目录)
//
// 汇总：tree bytes=4600 files=5 dirs=5；sub bytes=1500 files=2 dirs=2；
// deep bytes=800；other bytes=2000；empty bytes=0 files=0 dirs=1。
func buildFixture(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	tree := filepath.Join(root, "tree")

	writeFile(t, filepath.Join(tree, "a.txt"), 500)
	writeFile(t, filepath.Join(tree, "b.txt"), 600)
	writeFile(t, filepath.Join(tree, "sub", "c.txt"), 700)
	writeFile(t, filepath.Join(tree, "sub", "deep", "d.txt"), 800)
	writeFile(t, filepath.Join(tree, "other", "e.txt"), 2000)
	mustMkdir(t, filepath.Join(tree, "empty"))

	return tree
}

func writeFile(t *testing.T, path string, size int) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatalf("MkdirAll(%s): %v", filepath.Dir(path), err)
	}
	if err := os.WriteFile(path, bytes.Repeat([]byte("x"), size), 0o644); err != nil {
		t.Fatalf("WriteFile(%s): %v", path, err)
	}
}

func mustMkdir(t *testing.T, path string) {
	t.Helper()
	if err := os.MkdirAll(path, 0o755); err != nil {
		t.Fatalf("MkdirAll(%s): %v", path, err)
	}
}
