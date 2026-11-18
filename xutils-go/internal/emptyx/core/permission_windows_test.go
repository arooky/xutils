//go:build windows

package core_test

import (
	"os"
	"os/exec"
	"os/user"
	"testing"
)

func denyDirectoryList(t *testing.T, dir string) {
	t.Helper()
	current, err := user.Current()
	if err != nil {
		t.Fatal(err)
	}
	// 仅拒绝本测试目录的列举位，不继承到子项；SID 避免显示名称与域解析歧义。
	principal := "*" + current.Uid
	if out, err := exec.Command("icacls", dir, "/deny", principal+":(RD)").CombinedOutput(); err != nil {
		t.Fatalf("设置临时目录 ACL 失败：%v %s", err, out)
	}
	t.Cleanup(func() {
		if out, err := exec.Command("icacls", dir, "/remove:d", principal).CombinedOutput(); err != nil {
			t.Errorf("恢复临时目录 ACL 失败：%v %s", err, out)
		}
	})
}

func makePermissionDirLink(t *testing.T, link, target string) {
	t.Helper()
	if out, err := exec.Command("cmd", "/c", "mklink", "/J", link, target).CombinedOutput(); err != nil {
		t.Fatalf("创建临时 junction 失败：%v %s", err, out)
	}
	t.Cleanup(func() {
		if err := os.Remove(link); err != nil {
			t.Errorf("移除临时 junction 失败：%v", err)
		}
	})
}
