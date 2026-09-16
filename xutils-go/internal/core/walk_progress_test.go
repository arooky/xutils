package core

import (
	"testing"
)

// 本文件覆盖进度回调 Progress（文档 §5.9）的 core 层单测。

// TestStatPath_ProgressCallback 验证 Progress 回调在遍历过程中被正确调用，
// 且传入的是累计值（files, dirs, bytes 单调递增）。
func TestStatPath_ProgressCallback(t *testing.T) {
	tree := buildFixture(t)

	type snapshot struct {
		files, dirs, bytes int64
	}
	var snapshots []snapshot

	rep, e := StatPath(tree, WalkOptions{
		Progress: func(files, dirs, bytes int64) {
			snapshots = append(snapshots, snapshot{files, dirs, bytes})
		},
	})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}

	// Progress 应至少被调用若干次（每个条目处理完后调用一次）。
	if len(snapshots) == 0 {
		t.Fatal("Progress 回调应至少被调用一次")
	}

	// 最终累计值应与报告一致（files 和 bytes 从 walkState 追踪）。
	last := snapshots[len(snapshots)-1]
	if last.files != rep.Files {
		t.Errorf("最终 Progress files = %d, 报告 Files = %d", last.files, rep.Files)
	}
	if last.bytes != rep.Bytes {
		t.Errorf("最终 Progress bytes = %d, 报告 Bytes = %d", last.bytes, rep.Bytes)
	}

	// 验证累计值单调递增（bytes 不回退）。
	for i := 1; i < len(snapshots); i++ {
		if snapshots[i].bytes < snapshots[i-1].bytes {
			t.Errorf("Progress bytes 应单调递增：snapshots[%d].bytes=%d < snapshots[%d].bytes=%d",
				i, snapshots[i].bytes, i-1, snapshots[i-1].bytes)
		}
		if snapshots[i].files < snapshots[i-1].files {
			t.Errorf("Progress files 应单调递增：snapshots[%d].files=%d < snapshots[%d].files=%d",
				i, snapshots[i].files, i-1, snapshots[i-1].files)
		}
	}
}

// TestStatPath_ProgressNilSafe 验证 Progress 为 nil 时不 panic（正常遍历）。
func TestStatPath_ProgressNilSafe(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{Progress: nil})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("Bytes = %d, 期望 4600（Progress=nil 不影响结果）", rep.Bytes)
	}
}
