package core

import (
	"context"
	"os"
	"testing"

	"golang.org/x/sys/windows"
)

func TestPIDUnknownWindows(t *testing.T) {
	// 真实的只读查询句柄缺少 SYNCHRONIZE，不依赖测试用户是否有权打开系统进程。
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(os.Getpid()))
	if err != nil {
		t.Fatal(err)
	}
	defer windows.CloseHandle(h)
	for _, tc := range []struct {
		handle windows.Handle
		exit   int
		msg    string
	}{
		{h, ExitPermission, "permission denied"},
		{0, ExitNotReady, "process status unknown"},
	} {
		for _, invert := range []bool{false, true} {
			got := Wait(context.Background(), Options{
				Kind: KindPid, Once: true, Invert: invert,
				Probe: func(context.Context) ProbeResult { return pidResult(processHandleAlive(tc.handle)) },
			})
			if got.ExitCode != tc.exit || got.Report.Satisfied || got.Report.LastMessage != tc.msg {
				t.Errorf("句柄 %d，反向 %v，退出 %d，报告 %+v", tc.handle, invert, got.ExitCode, got.Report)
			}
		}
	}
}
