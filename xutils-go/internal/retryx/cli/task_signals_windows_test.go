//go:build windows

package cli

import (
	"fmt"
	"os"
	"os/exec"
	"syscall"

	"golang.org/x/sys/windows"
)

func prepareRetryxSignalConsole() error {
	kernel := windows.NewLazySystemDLL("kernel32.dll")
	_, _, _ = kernel.NewProc("FreeConsole").Call()
	ok, _, err := kernel.NewProc("AllocConsole").Call()
	if ok == 0 {
		return fmt.Errorf("创建测试辅助进程私有控制台：%w", err)
	}
	window, _, _ := kernel.NewProc("GetConsoleWindow").Call()
	_, _, _ = windows.NewLazySystemDLL("user32.dll").NewProc("ShowWindow").Call(window, 0)
	return nil
}

func retryxRuntimeSignals() []string { return []string{"interrupt"} }

func configureRetryxSignalProcess(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: syscall.CREATE_NEW_PROCESS_GROUP}
}

func sendRetryxSignal(process *os.Process, _ string) (int, error) {
	// Ctrl+Break 仅送自建组；Go 将其与 Ctrl+C 同映射为 os.Interrupt。
	ok, _, err := windows.NewLazySystemDLL("kernel32.dll").NewProc("GenerateConsoleCtrlEvent").Call(windows.CTRL_BREAK_EVENT, uintptr(process.Pid))
	if ok == 0 {
		return 130, fmt.Errorf("私有进程组 Ctrl+Break：%w", err)
	}
	return 130, nil
}
