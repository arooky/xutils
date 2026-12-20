//go:build windows

package cli

import (
	"fmt"
	"os"
	"os/exec"
	"syscall"

	"golang.org/x/sys/windows"
)

func configureDnsxSignalHelper(cmd *exec.Cmd) {
	// 辅助进程启动时即使用私有无窗口控制台，避免先分配窗口再隐藏时被终端关闭。
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: windows.CREATE_NO_WINDOW}
}

func dnsxRuntimeSignals() []string { return []string{"interrupt"} }

func configureDnsxSignalProcess(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: syscall.CREATE_NEW_PROCESS_GROUP}
}

func sendDnsxSignal(process *os.Process, _ string) (int, error) {
	// Ctrl+Break 仅送自建组；Go 将其与 Ctrl+C 同映射为 os.Interrupt。
	ok, _, err := windows.NewLazySystemDLL("kernel32.dll").NewProc("GenerateConsoleCtrlEvent").Call(windows.CTRL_BREAK_EVENT, uintptr(process.Pid))
	if ok == 0 {
		return 130, fmt.Errorf("私有进程组 Ctrl+Break：%w", err)
	}
	return 130, nil
}
