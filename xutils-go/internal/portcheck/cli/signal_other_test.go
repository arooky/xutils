//go:build !unix

package cli

import "testing"

func TestExecUnixSignals(t *testing.T) {
	t.Skip("当前平台不是 Unix，无法向进程实发 SIGINT/SIGTERM；130/143 信号链路未验证")
}
