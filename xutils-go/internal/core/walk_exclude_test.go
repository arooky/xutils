package core

import (
	"path/filepath"
	"strings"
	"testing"
)

// 本文件覆盖 --exclude glob 排除过滤（文档 §5.7）的 core 层单测。

// TestStatPath_ExcludeByName 验证按裸文件名排除：--exclude sub 应跳过 sub 目录及其全部内容。
func TestStatPath_ExcludeByName(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{"sub"}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 排除 sub（含 c.txt:700 + deep/d.txt:800 = 1500 字节，2 文件，2 目录）后：
	// bytes = 4600-1500 = 3100, files = 5-2 = 3, dirs = 5-2 = 3
	if rep.Bytes != 3100 {
		t.Errorf("Bytes = %d, 期望 3100", rep.Bytes)
	}
	if rep.Files != 3 {
		t.Errorf("Files = %d, 期望 3", rep.Files)
	}
	if rep.Dirs != 3 {
		t.Errorf("Dirs = %d, 期望 3", rep.Dirs)
	}
}

// TestStatPath_ExcludeByGlob 验证 glob 模式排除：--exclude "*.txt" 排除所有 .txt 文件。
func TestStatPath_ExcludeByGlob(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{"*.txt"}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 所有 .txt 文件被排除（a.txt:500, b.txt:600, c.txt:700, d.txt:800, e.txt:2000）
	// 但目录不受影响，所以 bytes=0, files=0, dirs=5（目录结构保留但文件全排除）
	if rep.Bytes != 0 {
		t.Errorf("Bytes = %d, 期望 0", rep.Bytes)
	}
	if rep.Files != 0 {
		t.Errorf("Files = %d, 期望 0", rep.Files)
	}
	if rep.Dirs != 5 {
		t.Errorf("Dirs = %d, 期望 5", rep.Dirs)
	}
}

// TestStatPath_ExcludeByRelPath 验证相对路径匹配：--exclude "sub/deep" 只排除 sub/deep。
func TestStatPath_ExcludeByRelPath(t *testing.T) {
	tree := buildFixture(t)
	// filepath.Rel 在各平台生成正确分隔符的相对路径
	pattern := filepath.Join("sub", "deep")
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{pattern}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 排除 sub/deep（d.txt:800, 1 文件, 1 目录）后：
	// bytes = 4600-800 = 3800, files = 5-1 = 4, dirs = 5-1 = 4
	if rep.Bytes != 3800 {
		t.Errorf("Bytes = %d, 期望 3800", rep.Bytes)
	}
	if rep.Files != 4 {
		t.Errorf("Files = %d, 期望 4", rep.Files)
	}
	if rep.Dirs != 4 {
		t.Errorf("Dirs = %d, 期望 4", rep.Dirs)
	}
}

// TestStatPath_ExcludeMultiple 验证多个排除模式同时生效。
func TestStatPath_ExcludeMultiple(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{"sub", "other"}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 排除 sub(1500, 2files, 2dirs) + other(2000, 1file, 1dir) 后：
	// bytes = 4600-1500-2000 = 1100, files = 5-2-1 = 2, dirs = 5-2-1 = 2
	if rep.Bytes != 1100 {
		t.Errorf("Bytes = %d, 期望 1100", rep.Bytes)
	}
	if rep.Files != 2 {
		t.Errorf("Files = %d, 期望 2", rep.Files)
	}
	if rep.Dirs != 2 {
		t.Errorf("Dirs = %d, 期望 2", rep.Dirs)
	}
}

// TestStatPath_ExcludeTrace 验证排除时 trace 回调被触发。
func TestStatPath_ExcludeTrace(t *testing.T) {
	tree := buildFixture(t)
	var traces []string
	_, e := StatPath(tree, WalkOptions{
		ExcludePatterns: []string{"sub"},
		Trace:           collectTrace(&traces),
	})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	found := false
	for _, tr := range traces {
		if strings.Contains(tr, "排除") {
			found = true
			break
		}
	}
	if !found {
		t.Errorf("trace 应含排除决策行，实际 traces=%v", traces)
	}
}

// TestMatchExclude 验证纯函数 matchExclude 的匹配逻辑。
// 注意：matchExclude 会把 '\' 归一为 '/' 再 path.Match，跨平台分隔符等价；
// 测试仍用 filepath.Join 构造平台原生相对路径。
func TestMatchExclude(t *testing.T) {
	tests := []struct {
		relPath  string
		name     string
		patterns []string
		want     bool
	}{
		{"sub", "sub", []string{"sub"}, true},
		{filepath.Join("sub", "deep"), "deep", []string{"sub"}, false},
		{"node_modules", "node_modules", []string{"node_modules"}, true},
		{".git", ".git", []string{".git"}, true},
		{"a.txt", "a.txt", []string{"*.txt"}, true},
		{filepath.Join("sub", "c.txt"), "c.txt", []string{"*.txt"}, true}, // 裸文件名匹配
		{"sub", "sub", []string{"other", "sub"}, true},                    // 多模式任一命中
		{"sub", "sub", []string{"other"}, false},
	}
	for _, tt := range tests {
		got := matchExclude(tt.relPath, tt.name, tt.patterns)
		if got != tt.want {
			t.Errorf("matchExclude(%q, %q, %v) = %v, 期望 %v", tt.relPath, tt.name, tt.patterns, got, tt.want)
		}
	}
}
