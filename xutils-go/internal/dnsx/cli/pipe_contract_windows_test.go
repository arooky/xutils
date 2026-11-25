//go:build windows

package cli

import "os/exec"

func expectedDNSPipeExit(e error, _ bool) bool {
	x, ok := e.(*exec.ExitError)
	return ok && x.ExitCode() == 1
}
