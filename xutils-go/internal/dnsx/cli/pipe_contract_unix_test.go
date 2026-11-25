//go:build unix

package cli

import (
	"os/exec"
	"syscall"
)

func expectedDNSPipeExit(e error, management bool) bool {
	x, ok := e.(*exec.ExitError)
	if !ok {
		return false
	}
	if !management {
		return x.ExitCode() == 1
	}
	status, ok := x.Sys().(syscall.WaitStatus)
	return ok && status.Signal() == syscall.SIGPIPE
}
