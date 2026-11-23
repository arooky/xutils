//go:build !windows

package core

import (
	"os"
	"runtime"
	"strconv"
	"strings"
	"syscall"
)

func processStillRunning(pid int) bool {
	// orphan被杀后可能暂留僵尸；它已不能执行或持管道，PID1何时回收不是探测保证。
	if runtime.GOOS == "linux" {
		if raw, err := os.ReadFile("/proc/" + strconv.Itoa(pid) + "/stat"); err == nil {
			if end := strings.LastIndexByte(string(raw), ')'); end >= 0 && len(raw) > end+2 && raw[end+2] == 'Z' {
				return false
			}
		}
	}
	err := syscall.Kill(pid, 0)
	return err == nil
}
