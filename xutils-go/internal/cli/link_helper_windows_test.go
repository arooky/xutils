//go:build windows

package cli

import (
	"os"
	"os/exec"
	"testing"
)

// makeDirLink 在 Windows 上创建指向 target 目录的 junction（目录联接），用于 CLI 级
// --follow 环/优先级测试（#9/#11）。junction 是名字代理 reparse point，被 isLink 识别为链接。
//
// 用 cmd 内建的 mklink /J 而非 os.Symlink：创建 junction 无需管理员权限或开发者模式，
// 比目录符号链接更稳妥，故环/跟随用例可在 Windows 可靠构造。target 需绝对路径。
// 返回 false 表示当前环境无法创建（调用方应 t.Skip）。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	cmd := exec.Command("cmd", "/c", "mklink", "/J", link, target)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Logf("创建 junction 失败（%v）：%s", err, out)
		return false
	}
	// 先于 t.TempDir 的 RemoveAll 移除 junction 本身（os.Remove 只删联接、不动目标）。
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
