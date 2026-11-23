//go:build windows

package core

import (
	"context"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"testing"

	"golang.org/x/sys/windows"
)

func TestWindowsIsolationFailureDoesNotResumeCommand(t *testing.T) {
	marker := filepath.Join(t.TempDir(), "unexpected-resume")
	// 同一测试程序只有实际恢复运行后才可能写入标记。
	t.Setenv("RETRYX_ISOLATION_MARKER", marker)
	var child *os.Process
	result := runWithProcessTree(context.Background(), RunRequest{Path: os.Args[0], Args: []string{"-test.run=^TestWindowsIsolationMarker$"}}, func(cmd *exec.Cmd) error {
		child = cmd.Process
		return errors.New("测试注入：无法创建私有Job")
	})
	if result.ExitCode != ExitStartFailed || result.StartErr == nil || child == nil {
		t.Fatalf("隔离失败未关闭：%+v", result)
	}
	if _, err := os.Stat(marker); !os.IsNotExist(err) {
		t.Fatal("未隔离的进程被恢复运行")
	}
	handle, err := windows.OpenProcess(windows.SYNCHRONIZE, false, uint32(child.Pid))
	if err == nil {
		defer windows.CloseHandle(handle)
		if status, err := windows.WaitForSingleObject(handle, 0); err != nil || status != windows.WAIT_OBJECT_0 {
			t.Fatalf("隔离失败留下挂起进程：status=%d error=%v", status, err)
		}
	}
}

func TestWindowsIsolationMarker(t *testing.T) {
	if marker := os.Getenv("RETRYX_ISOLATION_MARKER"); marker != "" {
		if err := os.WriteFile(marker, []byte("unexpected"), 0600); err != nil {
			t.Fatal(err)
		}
	}
}
