//go:build unix

package cli

import (
	"os/exec"
	"syscall"
)

func isExpectedBrokenPipeExit(e error) bool {
	x, ok := e.(*exec.ExitError)
	if !ok {
		return false
	}
	status, ok := x.Sys().(syscall.WaitStatus)
	return ok && status.Signal() == syscall.SIGPIPE
}
