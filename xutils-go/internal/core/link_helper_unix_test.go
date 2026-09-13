//go:build !windows

package core

import (
	"os"
	"testing"
)

// makeDirLink 在 Unix 上创建指向 target 目录的符号链接，用于 --follow 环检测回归测试。
// 符号链接由 info.Mode()&fs.ModeSymlink 判定为链接（见 walk.go 的 isLink，文档 §5.3）。
// 返回 false 表示当前环境无法创建（调用方应 t.Skip）。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	if err := os.Symlink(target, link); err != nil {
		t.Logf("创建符号链接失败（%v）", err)
		return false
	}
	// 先于 t.TempDir 的 RemoveAll 移除链接本身，保持清理顺序稳定。
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
