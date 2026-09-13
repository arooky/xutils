//go:build !windows

package cli

import (
	"os"
	"testing"
)

// makeDirLink 在 Unix 上创建指向 target 目录的符号链接，用于 CLI 级 --follow 环/优先级测试（#9/#11）。
// 返回 false 表示当前环境无法创建（调用方应 t.Skip）。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	if err := os.Symlink(target, link); err != nil {
		t.Logf("创建符号链接失败（%v）", err)
		return false
	}
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
