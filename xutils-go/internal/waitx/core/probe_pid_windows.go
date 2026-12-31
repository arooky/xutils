//go:build windows

package core

import (
	"errors"
	"fmt"
	"math"

	"golang.org/x/sys/windows"
)

const maxPID = math.MaxUint32

func pidAlive(pid uint32) (bool, error) {
	h, err := windows.OpenProcess(windows.SYNCHRONIZE, false, pid)
	if errors.Is(err, windows.ERROR_INVALID_PARAMETER) {
		return false, nil
	}
	if err != nil {
		return false, err
	}
	defer windows.CloseHandle(h)
	return processHandleAlive(h)
}

// 259 也是合法退出码。只检查本次打开的进程对象，避免再次按 PID 查询时换了对象。
func processHandleAlive(h windows.Handle) (bool, error) {
	status, err := windows.WaitForSingleObject(h, 0)
	if err != nil {
		return false, err
	}
	switch status {
	case windows.WAIT_OBJECT_0:
		return false, nil
	case uint32(windows.WAIT_TIMEOUT):
		return true, nil
	default:
		return false, fmt.Errorf("未知进程等待状态 %#x", status)
	}
}
