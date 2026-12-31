//go:build unix

package core

import (
	"errors"
	"math"

	"golang.org/x/sys/unix"
)

// pid_t 为有符号整数，负值会将探测目标改为进程组。
const maxPID = math.MaxInt32

func pidAlive(pid uint32) (bool, error) {
	err := unix.Kill(int(pid), 0)
	if err == nil || errors.Is(err, unix.EPERM) {
		return true, nil
	}
	if errors.Is(err, unix.ESRCH) {
		return false, nil
	}
	return false, err
}
