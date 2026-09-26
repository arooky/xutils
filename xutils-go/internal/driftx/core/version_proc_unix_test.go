//go:build !windows

package core

import "syscall"

func processStillRunning(pid int) bool {
	err := syscall.Kill(pid, 0)
	return err == nil
}
