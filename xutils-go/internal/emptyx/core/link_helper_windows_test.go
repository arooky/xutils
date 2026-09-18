//go:build windows

package core

import (
	"os"
	"os/exec"
	"path/filepath"
	"testing"
)

// makeDirLink 在 Windows 上创建指向 target 的 junction（无需管理员）。造不出则返回 false，调用方 t.Skip。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	absTarget, err := filepath.Abs(target)
	if err != nil {
		t.Logf("Abs target 失败：%v", err)
		return false
	}
	cmd := exec.Command("cmd", "/c", "mklink", "/J", link, absTarget)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Logf("创建 junction 失败（%v）：%s", err, out)
		return false
	}
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
