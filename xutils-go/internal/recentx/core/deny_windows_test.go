//go:build windows

package core

import (
	"os"
	"os/exec"
	"testing"
)

// tryDenyList 尝试去掉当前用户对目录的列出权限。做不到时返回 false，调用方跳过并说明。
func tryDenyList(t *testing.T, dir string) bool {
	t.Helper()
	user := os.Getenv("USERNAME")
	domain := os.Getenv("USERDOMAIN")
	var principals []string
	if user != "" {
		principals = append(principals, user)
		if domain != "" {
			principals = append(principals, domain+`\`+user)
		}
	}
	if len(principals) == 0 {
		t.Log("没有 USERNAME，无法构造拒绝列出的 ACL")
		return false
	}
	for _, principal := range principals {
		cmd := exec.Command("icacls", dir, "/deny", principal+":(OI)(CI)(RD)")
		out, err := cmd.CombinedOutput()
		if err != nil {
			t.Logf("icacls 拒绝 %s 失败（%v）：%s", principal, err, out)
			continue
		}
		who := principal
		t.Cleanup(func() {
			c := exec.Command("icacls", dir, "/remove:d", who)
			if cOut, cErr := c.CombinedOutput(); cErr != nil {
				t.Logf("恢复 ACL 失败（%v）：%s", cErr, cOut)
			}
		})
		f, oerr := os.Open(dir)
		if oerr != nil {
			return true
		}
		f.Close()
		undo := exec.Command("icacls", dir, "/remove:d", who)
		_, _ = undo.CombinedOutput()
	}
	return false
}
