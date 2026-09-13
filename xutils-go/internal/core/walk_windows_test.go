//go:build windows

package core

import (
	"os"
	"path/filepath"
	"strconv"
	"testing"
)

// TestStatPath_LongPath 验证 Windows 长路径（>260 字符）能被正确遍历统计（文档 §5.1）。
// Go 的 os 包在 Windows 10+ 自动处理长路径（必要时 \\?\ 前缀），无需 C# 那样的手动前缀。
func TestStatPath_LongPath(t *testing.T) {
	base := t.TempDir()
	deep := base
	for i := 0; i < 12; i++ {
		deep = filepath.Join(deep, "long-segment-padding-"+strconv.Itoa(i))
	}
	file := filepath.Join(deep, "file.txt")
	writeFile(t, file, 123)

	if len(file) <= 260 {
		t.Skipf("构造的路径未超过 260 字符（len=%d），跳过", len(file))
	}

	rep, e := StatPath(base, WalkOptions{})
	if e != nil {
		t.Fatalf("长路径 StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 123 || rep.Files != 1 {
		t.Errorf("长路径文件应被统计：Bytes = %d Files = %d, 期望 123/1", rep.Bytes, rep.Files)
	}
}

// TestStatPath_SymlinkNotFollow_Windows 验证 Windows 上 reparse point（符号链接/junction）
// 默认不跟随（文档 §5.3）。Windows 创建符号链接需管理员或开发者模式，无权限时跳过——
// 对应的可靠用例已在 walk_unix_test.go（!windows）覆盖。
func TestStatPath_SymlinkNotFollow_Windows(t *testing.T) {
	base := t.TempDir()
	writeFile(t, filepath.Join(base, "outside", "file.txt"), 400)
	mustMkdir(t, filepath.Join(base, "root", "data"))
	link := filepath.Join(base, "root", "data", "link")
	if err := os.Symlink(filepath.Join(base, "outside"), link); err != nil {
		t.Skipf("Windows 创建符号链接需管理员/开发者模式，跳过：%v", err)
	}

	rep, e := StatPath(filepath.Join(base, "root"), WalkOptions{Follow: false})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Files != 0 {
		t.Errorf("不跟随 reparse point 时不应计入目标文件：Files = %d, 期望 0", rep.Files)
	}
}
