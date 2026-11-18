//go:build unix

package core_test

import (
	"os"
	"testing"
)

func denyDirectoryList(t *testing.T, dir string) {
	t.Helper()
	if os.Geteuid() == 0 {
		t.Skip("root 可绕过目录权限；权限验收须用普通用户重跑")
	}
	// 保留搜索位以便链接目标 Stat 成功，只拒绝枚举目录内容。
	if err := os.Chmod(dir, 0o100); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := os.Chmod(dir, 0o755); err != nil {
			t.Errorf("恢复临时目录权限失败：%v", err)
		}
	})
}

func makePermissionDirLink(t *testing.T, link, target string) {
	t.Helper()
	if err := os.Symlink(target, link); err != nil {
		t.Fatal(err)
	}
}
