//go:build unix

package core

import (
	"os"
	"testing"
)

// tryDenyList 用 chmod 0 去掉目录列出权限。root 或 chmod 无效时返回 false。
func tryDenyList(t *testing.T, dir string) bool {
	t.Helper()
	if os.Geteuid() == 0 {
		t.Log("root 会绕过目录权限")
		return false
	}
	if err := os.Chmod(dir, 0); err != nil {
		t.Logf("chmod: %v", err)
		return false
	}
	t.Cleanup(func() { _ = os.Chmod(dir, 0o755) })
	f, err := os.Open(dir)
	if err != nil {
		return true
	}
	f.Close()
	return false
}
