//go:build windows

package core

import (
	"os"
	"os/exec"
	"testing"
)

// makeDirLink 在 Windows 上创建指向 target 目录的 junction（目录联接），用于 --follow
// 环检测回归测试。junction 是 reparse point，被 isLink 识别为链接（文档 §5.3）。
//
// 用 cmd 内建的 mklink /J 而非 os.Symlink：创建 junction 无需管理员权限或开发者模式，
// 比目录符号链接更稳妥，故 DAG/环用例可在 Windows 可靠构造。
// 返回 false 表示当前环境无法创建（调用方应 t.Skip）。
func makeDirLink(t *testing.T, link, target string) bool {
	t.Helper()
	// mklink 是 cmd 内建命令；/J 创建目录 junction，参数序为 <Link> <Target>，target 需绝对路径。
	cmd := exec.Command("cmd", "/c", "mklink", "/J", link, target)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Logf("创建 junction 失败（%v）：%s", err, out)
		return false
	}
	// 先于 t.TempDir 的 RemoveAll 移除 junction 本身（os.Remove 只删联接、不动目标），
	// 避免清理阶段遍历进联接造成误删或失败。
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}
