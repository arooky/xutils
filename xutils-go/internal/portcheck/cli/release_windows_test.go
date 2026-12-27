//go:build windows

package cli

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"syscall"
	"testing"
	"time"

	"golang.org/x/sys/windows"
)

// 在本任务专有隐藏控制台实发CTRL_C_EVENT，绝不向宿主或其他控制台广播。
func TestReleaseWindowsCtrlC(t *testing.T) {
	if os.Getenv("PORTCHECK_CTRL_HELPER") == "1" {
		// 新控制台仍可能继承忽略 Ctrl+C 的标志；只复位本夹具控制台及其子进程。
		reset := windows.NewLazySystemDLL("kernel32.dll").NewProc("SetConsoleCtrlHandler")
		if r, _, err := reset.Call(0, 0); r == 0 {
			t.Fatalf("SetConsoleCtrlHandler: %v", err)
		}
		ch := make(chan os.Signal, 1)
		signal.Notify(ch, os.Interrupt)
		defer signal.Stop(ch)
		send := func(int) error {
			proc := windows.NewLazySystemDLL("kernel32.dll").NewProc("GenerateConsoleCtrlEvent")
			r, _, err := proc.Call(0, 0)
			if r == 0 {
				return fmt.Errorf("GenerateConsoleCtrlEvent: %w", err)
			}
			return nil
		}
		bin := buildPortcheck(t)
		releaseSignalScenario(t, bin, 130, send)
		assertExecSignalReading(t, bin, 130, send)
		return
	}
	// 普通测试也传入自己构建的产物，helper不再创建孙级构建进程。
	bin := buildPortcheck(t)
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestReleaseWindowsCtrlC$", "-test.v")
	cmd.Env = append(os.Environ(), "PORTCHECK_CTRL_HELPER=1", "PORTCHECK_TEST_BINARY="+bin)
	if dir := os.Getenv("PORTCHECK_EVIDENCE_DIR"); dir != "" {
		cmd.Env = append(cmd.Env, "PORTCHECK_EVIDENCE_DIR="+dir+"/windows-ctrl-helper")
	}
	cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: windows.CREATE_NEW_CONSOLE, HideWindow: true}
	out, err := cmd.CombinedOutput()
	ctxErr := ctx.Err()
	t.Logf("专有控制台真实Ctrl+C证据：\n%s", out)
	if err != nil || ctxErr != nil {
		t.Fatalf("控制台helper失败：%v；超时=%v", err, ctxErr)
	}
}
