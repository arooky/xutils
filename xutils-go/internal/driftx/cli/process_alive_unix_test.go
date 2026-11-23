//go:build unix

package cli

import (
	"os"
	"runtime"
	"strconv"
	"strings"
	"syscall"
)

func procAlive(pid int) bool {
	// Linux已成为僵尸的自建进程不再执行；等待PID1回收不能算杀树失败。
	if runtime.GOOS == "linux" {
		if raw, err := os.ReadFile("/proc/" + strconv.Itoa(pid) + "/stat"); err == nil {
			if end := strings.LastIndexByte(string(raw), ')'); end >= 0 && len(raw) > end+2 && raw[end+2] == 'Z' {
				return false
			}
		}
	}
	p, err := os.FindProcess(pid)
	if err != nil {
		return false
	}
	return p.Signal(syscall.Signal(0)) == nil
}
