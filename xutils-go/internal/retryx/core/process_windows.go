//go:build windows

package core

import (
	"os"
	"os/exec"
)

func prepareSysProcAttr(cmd *exec.Cmd) {
	// v0.1：不建 Job Object；进程树终止延后到 v0.2（设计文档 §9）。
}

func killProcessTree(cmd *exec.Cmd) {
	if cmd.Process == nil {
		return
	}
	_ = cmd.Process.Kill()
}

// ForwardSignal v0.1 在 Windows 上退化为 Kill 直接子进程（os.Process.Signal 不可靠）。
func ForwardSignal(cmd *exec.Cmd, sig os.Signal) {
	_ = sig
	killProcessTree(cmd)
}

// InterruptSignals Windows 仅监听 Ctrl+C。
func InterruptSignals() []os.Signal {
	return []os.Signal{os.Interrupt}
}

// ExitCodeForSignal Windows 中断统一 130。
func ExitCodeForSignal(sig os.Signal) int {
	_ = sig
	return ExitInterrupted
}
