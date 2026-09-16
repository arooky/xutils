//go:build windows

package core

import (
	"path/filepath"
	"testing"
)

// 本文件覆盖 Windows 平台 --exclude 的跨分隔符与大小写语义（C2、W9，文档 §5.7）。

// TestMatchExclude_WindowsSeparatorEquivalence 验证 C2：Windows 上 --exclude "sub/file.txt"
// 与 --exclude "sub\\file.txt" 等价——normSep 把相对路径与模式都归一为 '/' 后用 path.Match，
// 消除 filepath.Rel 返回 '\' 分隔路径导致的静默失效。
func TestMatchExclude_WindowsSeparatorEquivalence(t *testing.T) {
	// Windows 上 filepath.Rel/Join 生成的相对路径以 '\' 分隔。
	rel := filepath.Join("sub", "file.txt") // => sub\file.txt
	if rel == "sub/file.txt" {
		t.Skip("当前平台相对路径不含反斜杠，无需对照，跳过")
	}
	if !matchExclude(rel, "file.txt", []string{"sub/file.txt"}) {
		t.Errorf("正斜杠模式应匹配反斜杠相对路径：matchExclude(%q, \"file.txt\", [sub/file.txt]) = false", rel)
	}
	if !matchExclude(rel, "file.txt", []string{`sub\file.txt`}) {
		t.Errorf("反斜杠模式应匹配反斜杠相对路径：matchExclude(%q, \"file.txt\", [sub\\file.txt]) = false", rel)
	}
}

// TestStatPath_ExcludeWindowsSlashPattern 端到端验证 C2：Windows 上含 '/' 的 --exclude 模式生效。
func TestStatPath_ExcludeWindowsSlashPattern(t *testing.T) {
	tree := buildFixture(t)
	// sub/c.txt 存在（700 字节）；用正斜杠模式 "sub/c.txt" 排除它。
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{"sub/c.txt"}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 排除 sub/c.txt(700) 后 bytes = 4600-700 = 3900（正斜杠模式在 Windows 应生效）。
	if rep.Bytes != 3900 {
		t.Errorf("Bytes = %d, 期望 3900（正斜杠模式应在 Windows 生效）", rep.Bytes)
	}
}

// TestExcludeCaseSensitive_Windows 验证 W9/文档 §5.7：Windows 上 --exclude 仍 case-sensitive，
// 大写 "Sub" 不匹配小写 "sub" 目录（即便 Windows 文件系统本身大小写不敏感）。
func TestExcludeCaseSensitive_Windows(t *testing.T) {
	tree := buildFixture(t)
	// pattern 用大写 "Sub"，应不匹配小写 sub 目录 → bytes 仍为完整 4600。
	rep, e := StatPath(tree, WalkOptions{ExcludePatterns: []string{"Sub"}})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("大写 Sub 不应匹配小写 sub：Bytes = %d, 期望 4600（完整）", rep.Bytes)
	}
	// 对照：小写 "sub" 应匹配并排除（1500 字节）→ bytes=3100。
	rep2, e2 := StatPath(tree, WalkOptions{ExcludePatterns: []string{"sub"}})
	if e2 != nil {
		t.Fatalf("StatPath 致命错误：%v", e2)
	}
	if rep2.Bytes != 3100 {
		t.Errorf("小写 sub 应匹配排除：Bytes = %d, 期望 3100", rep2.Bytes)
	}
}
