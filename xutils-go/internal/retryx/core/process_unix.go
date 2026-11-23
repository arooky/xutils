//go:build unix

package core

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareSysProcAttr(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
}

func attachProcessTree(_ *exec.Cmd) error { return nil }

func releaseProcessTree(_ *exec.Cmd) {}

func killProcessTree(cmd *exec.Cmd) {
	if cmd.Process == nil {
		return
	}
	_ = syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL)
}

// ForwardSignal 把信号转发给子进程组（设计文档 §8.4）。
func ForwardSignal(cmd *exec.Cmd, sig os.Signal) {
	if cmd.Process == nil {
		return
	}
	s, ok := sig.(syscall.Signal)
	if !ok {
		_ = syscall.Kill(-cmd.Process.Pid, syscall.SIGTERM)
		return
	}
	_ = syscall.Kill(-cmd.Process.Pid, s)
}

// InterruptSignals 是 retryx 自身监听并转发的信号。
func InterruptSignals() []os.Signal {
	return []os.Signal{os.Interrupt, syscall.SIGTERM}
}

// ExitCodeForSignal 对齐 shell 惯例：SIGINT=130，SIGTERM=143。
func ExitCodeForSignal(sig os.Signal) int {
	if sig == syscall.SIGTERM {
		return ExitSigTerm
	}
	return ExitInterrupted
}
