//go:build unix

package cli

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareCancelTarget(cmd *exec.Cmd) {}

func interruptProcess(p *os.Process) error {
	return p.Signal(syscall.SIGINT)
}

func killPID(pid int) error {
	p, err := os.FindProcess(pid)
	if err != nil {
		return err
	}
	return p.Kill()
}
