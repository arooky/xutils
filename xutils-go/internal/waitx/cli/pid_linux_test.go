package cli

import (
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"syscall"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

func TestPIDRejectsWrappedGroupLinux(t *testing.T) {
	t.Setenv("WAITX_RUNTIME_HELPER", "1")
	child := exec.Command(os.Args[0], "-test.run=^TestWaitxRuntimeHelper$", "--", "alive")
	child.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
	in, err := child.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	if err := child.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() {
		_ = in.Close()
		if child.ProcessState == nil {
			_ = child.Wait()
		}
	}()
	group, err := syscall.Getpgid(child.Process.Pid)
	if err != nil || group != child.Process.Pid {
		t.Fatalf("自建进程组 %d，子进程 %d，错误 %v", group, child.Process.Pid, err)
	}
	// 低 32 位作为有符号 pid_t 解释时会指向整个自建组。
	wrapped := strconv.FormatInt(1<<32-int64(group), 10)
	marker := filepath.Join(t.TempDir(), "执行次数")
	check := func() {
		t.Helper()
		for _, flags := range [][]string{{"--once"}, {"--once", "--invert"}} {
			args := append([]string{"--json", "pid", wrapped}, flags...)
			args = append(args, "--", os.Args[0], "-test.run=^TestWaitxRuntimeHelper$", "--", "mark", marker)
			out, diag, exit := runCLI(args...)
			var env output.Envelope
			if exit != 3 || json.Unmarshal([]byte(out), &env) != nil || env.OK || env.Result != nil ||
				env.Error == nil || env.Error.Code != "invalid_input" {
				t.Errorf("参数 %q，退出 %d，结果 %s，诊断 %s", args, exit, out, diag)
			}
			if _, err := os.Stat(marker); !os.IsNotExist(err) {
				t.Errorf("无效 PID 不应执行后续程序，标记错误 %v", err)
			}
		}
	}
	check()
	_ = in.Close()
	if err := child.Wait(); err != nil {
		t.Fatal(err)
	}
	check()
}
