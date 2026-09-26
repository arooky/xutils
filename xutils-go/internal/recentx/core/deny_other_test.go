//go:build !windows && !unix

package core

import "testing"

func tryDenyList(t *testing.T, _ string) bool {
	t.Helper()
	t.Log("当前平台没有可移植的目录拒绝列出手段")
	return false
}
