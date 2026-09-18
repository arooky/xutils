//go:build !windows

package core

import (
	"os"
	"testing"
)

// makeDirLink 在 Unix 上创建指向 target 的目录符号链接。造不出则返回 false，调用方 t.Skip。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	if err := os.Symlink(target, link); err != nil {
		t.Logf("创建目录符号链接失败：%v", err)
		return false
	}
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
