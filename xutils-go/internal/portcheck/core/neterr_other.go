//go:build !windows

package core

import "syscall"

const (
	nativeRefused = syscall.ECONNREFUSED
	nativeTimeout = syscall.ETIMEDOUT
)

func udpPortReset(error) bool { return false }
