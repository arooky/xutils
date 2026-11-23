//go:build !windows

package core

import (
	"os/exec"
	"syscall"
)

func prepareVersionProcess(cmd *exec.Cmd)  { cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true} }
func attachVersionProcess(*exec.Cmd) error { return nil }
func releaseVersionProcess(cmd *exec.Cmd)  { killVersionProcess(cmd) }
func killVersionProcess(cmd *exec.Cmd) {
	if cmd.Process != nil {
		_ = syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL)
	}
}
