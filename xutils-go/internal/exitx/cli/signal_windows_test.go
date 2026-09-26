//go:build windows

package cli

import "testing"

func TestRealRunnerUnixSignalExitCode(t *testing.T) {
	t.Skip("Windows 的 WaitStatus.Signaled 恒为 false，TerminateProcess 只产生退出码。Go 在 Unix 信号终止时 ExitCode() 返回 -1 的路径未在本机验证。本测试不把 -1 当成 Windows 状态码，也不套用 128+signal。")
}
