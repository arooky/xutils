//go:build windows

package cli

import "os/exec"

func isExpectedBrokenPipeExit(e error) bool {
	x, ok := e.(*exec.ExitError)
	return ok && x.ExitCode() == 1
}
