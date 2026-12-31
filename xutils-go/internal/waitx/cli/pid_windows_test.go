package cli

import (
	"encoding/json"
	"os/exec"
	"strconv"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/output"
	"golang.org/x/sys/windows"
)

func TestPIDRetainedExitWindows(t *testing.T) {
	for _, code := range []int{23, 259} {
		t.Run(strconv.Itoa(code), func(t *testing.T) {
			cmd := exec.Command("cmd.exe", "/d", "/c", "exit", strconv.Itoa(code))
			if err := cmd.Start(); err != nil {
				t.Fatal(err)
			}
			// Wait 会关闭 Go 持有的句柄，另留一个使已退出进程对象仍可查询。
			pid := cmd.Process.Pid
			handle, err := windows.OpenProcess(windows.SYNCHRONIZE, false, uint32(pid))
			if err != nil {
				_ = cmd.Wait()
				t.Fatal(err)
			}
			defer windows.CloseHandle(handle)
			if err := cmd.Wait(); err == nil || cmd.ProcessState.ExitCode() != code {
				t.Fatalf("子进程退出码应为 %d，得到 %v", code, err)
			}
			for _, invert := range []bool{false, true} {
				args := []string{"--json", "--timeout", "2s", "pid", strconv.Itoa(pid)}
				if invert {
					args = append(args, "--once", "--invert")
				}
				out, diag, exit := runCLI(args...)
				var env output.Envelope
				if exit != map[bool]int{false: 0, true: 1}[invert] || json.Unmarshal([]byte(out), &env) != nil ||
					env.OK == invert || env.Result == nil || env.Result.Satisfied == invert ||
					env.Result.Attempts != 1 || env.Result.LastMessage != "not found" {
					t.Fatalf("参数 %q，退出 %d，结果 %s，诊断 %s", args, exit, out, diag)
				}
			}
		})
	}
}
