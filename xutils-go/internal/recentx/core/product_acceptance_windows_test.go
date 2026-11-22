//go:build windows

package core

import (
	"golang.org/x/sys/windows"
	"os"
	"os/exec"
	"testing"
	"time"
)

func assertOrdinaryUser(t *testing.T) {
	t.Helper()
	token, err := windows.OpenCurrentProcessToken()
	if err != nil {
		t.Fatal(err)
	}
	defer token.Close()
	t.Logf("Windows用户=%s\\%s elevated=%v", os.Getenv("USERDOMAIN"), os.Getenv("USERNAME"), token.IsElevated())
	if token.IsElevated() {
		t.Fatal("权限负例必须用非提升普通用户令牌")
	}
}
func denyFileRead(t *testing.T, path string) {
	t.Helper()
	who := os.Getenv("USERDOMAIN") + `\` + os.Getenv("USERNAME")
	cmd := exec.Command("icacls", path, "/deny", who+":(RD)")
	out, err := cmd.CombinedOutput()
	t.Logf("文件拒读ACL exit=%v output=%s", err, out)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		out, err := exec.Command("icacls", path, "/remove:d", who).CombinedOutput()
		if err != nil {
			t.Errorf("恢复文件ACL: %v %s", err, out)
		}
	})
}
func makeNonRegular(t *testing.T, root string) {
	t.Helper()
	t.Log("Windows目录树无POSIX FIFO/socket；本平台以真实junction覆盖重解析非普通节点")
}
func setProductCreation(t *testing.T, path string, want time.Time) {
	t.Helper()
	if err := trySetFileTimes(path, &want, nil, nil); err != nil {
		t.Fatal("SetFileTime失败", err)
	}
	info, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	_, _, got := fileTimes(info)
	t.Logf("CreationTime 请求=%s 读回=%s", FormatMtime(want), FormatMtime(got))
	if !got.Equal(want) {
		t.Skip("文件系统不能保存请求CreationTime；已保留读回")
	}
}
