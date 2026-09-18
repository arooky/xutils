//go:build unix

package core

import (
	"errors"

	"golang.org/x/sys/unix"
)

// pidAlive 用 kill(pid, 0) 查询进程是否存在（设计文档 §2.3 pid）。信号 0 不送达。
func pidAlive(pid int) bool {
	err := unix.Kill(pid, 0)
	if err == nil || errors.Is(err, unix.EPERM) {
		return true
	}
	if errors.Is(err, unix.ESRCH) {
		return false
	}
	return true
}
