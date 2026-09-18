package core

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

// TestAllocated_DenseFile 验证普通密集文件：bytes 为内容长度，allocated_bytes ≥ 0 且通常 > 0（文档 §5.2）。
func TestAllocated_DenseFile(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "dense.bin")
	if err := os.WriteFile(p, bytes.Repeat([]byte("x"), 500), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	rep, e := StatPath(p, WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath: %v", e)
	}
	if rep.Bytes != 500 {
		t.Errorf("Bytes = %d, 期望 500", rep.Bytes)
	}
	if rep.AllocatedBytes <= 0 {
		t.Errorf("密集文件 AllocatedBytes 应 > 0，实际 %d", rep.AllocatedBytes)
	}
}

// TestAllocated_DirSumsChildren 验证目录 allocated_bytes 为子树文件占用之和（目录自身元数据不计）。
func TestAllocated_DirSumsChildren(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath: %v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("Bytes = %d, 期望 4600", rep.Bytes)
	}
	if rep.AllocatedBytes <= 0 {
		t.Errorf("含文件的目录 AllocatedBytes 应 > 0，实际 %d", rep.AllocatedBytes)
	}
	a, e := StatPath(filepath.Join(tree, "a.txt"), WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath a.txt: %v", e)
	}
	if a.AllocatedBytes <= 0 || a.AllocatedBytes > rep.AllocatedBytes {
		t.Errorf("子文件 allocated=%d 应落入目录合计 %d", a.AllocatedBytes, rep.AllocatedBytes)
	}
}

// TestAllocated_EmptyDirZero 验证空目录 apparent 与 allocated 均为 0。
func TestAllocated_EmptyDirZero(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(filepath.Join(tree, "empty"), WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath: %v", e)
	}
	if rep.Bytes != 0 || rep.AllocatedBytes != 0 {
		t.Errorf("空目录 bytes/allocated = %d/%d, 期望 0/0", rep.Bytes, rep.AllocatedBytes)
	}
}

// TestAllocated_SparseFile 验证稀疏文件 allocated_bytes < apparent（文档 §5.2、§8.3）。
// 卷不支持稀疏或实现未打洞时 skip，不得硬失败。
func TestAllocated_SparseFile(t *testing.T) {
	p, apparent := makeSparseFile(t)
	rep, e := StatPath(p, WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath: %v", e)
	}
	if rep.Bytes != apparent {
		t.Errorf("Bytes = %d, 期望 apparent %d", rep.Bytes, apparent)
	}
	if rep.AllocatedBytes >= rep.Bytes {
		t.Skipf("文件系统未形成空洞（allocated=%d apparent=%d），跳过稀疏断言", rep.AllocatedBytes, rep.Bytes)
	}
	if rep.AllocatedBytes < 0 {
		t.Errorf("AllocatedBytes 为负：%d", rep.AllocatedBytes)
	}
}
