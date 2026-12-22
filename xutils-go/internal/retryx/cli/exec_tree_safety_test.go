package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/output"
)

// 私有控制台/信号只位于该测试子进程；不触及运行测试的用户控制台。
func TestRetryxExecCancellationHelper(t *testing.T) {
	if os.Getenv("RETRYX_EXEC_CANCELLATION_HELPER") != "1" {
		return
	}
	index := 0
	for index < len(os.Args) && os.Args[index] != "--" {
		index++
	}
	args := os.Args[index+1:]
	bin, helper, mode, signalName := args[0], args[1], args[2], args[3]
	if err := prepareRetryxSignalConsole(); err != nil {
		t.Fatal(err)
	}
	dir := t.TempDir()
	pidfile := filepath.Join(dir, "pids.json")
	sentinel := exec.Command(helper, "worker")
	if err := sentinel.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() { _ = sentinel.Process.Kill(); _ = sentinel.Wait() }()
	cmd := exec.Command(bin, "--json", "-n", "3", "--", helper, mode, pidfile)
	configureRetryxSignalProcess(cmd)
	var stdout, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	defer cmd.Process.Kill()
	var pids []int
	deadline := time.Now().Add(7 * time.Second)
	for {
		if data, err := os.ReadFile(pidfile); err == nil && json.Unmarshal(data, &pids) == nil && len(pids) == 2 {
			break
		}
		select {
		case err := <-done:
			t.Fatalf("命令树未就绪：%v stdout=%s stderr=%s", err, stdout.String(), stderr.String())
		default:
		}
		if time.Now().After(deadline) {
			t.Fatal("本任务进程树就绪超时")
		}
		time.Sleep(5 * time.Millisecond)
	}
	for _, pid := range pids {
		process, err := os.FindProcess(pid)
		if err != nil {
			t.Fatal(err)
		}
		defer func() { _ = process.Kill(); _ = process.Release() }()
	}
	if !procAlive(pids[0]) || !procAlive(pids[1]) {
		t.Fatal("发送取消前自建子孙必须存活")
	}
	start := time.Now()
	want, err := sendRetryxSignal(cmd.Process, signalName)
	if err != nil {
		t.Fatal(err)
	}
	select {
	case err := <-done:
		exit, ok := err.(*exec.ExitError)
		if !ok || exit.ExitCode() != want {
			t.Fatalf("取消退出码错误：%v stdout=%s stderr=%s", err, stdout.String(), stderr.String())
		}
	case <-time.After(3 * time.Second):
		t.Fatal("取消3秒后retryx仍存活")
	}
	var env output.Envelope
	if err := json.Unmarshal(stdout.Bytes(), &env); err != nil || env.OK || env.Result == nil || env.Result.AttemptsUsed != 1 || env.Result.FinalExitCode != want {
		t.Fatalf("取消JSON不完整：%v %s", err, stdout.String())
	}
	if env.Error == nil || env.Error.Code != "interrupted" || !strings.Contains(env.Error.Message, "取消") ||
		len(env.Result.History) != 1 || env.Result.History[0].ExitCode != want || env.Result.History[0].TimedOut {
		t.Fatalf("取消错误或历史不完整：%s", stdout.String())
	}
	deadline = time.Now().Add(time.Second)
	for procAlive(pids[0]) || procAlive(pids[1]) {
		if time.Now().After(deadline) {
			t.Fatal("取消后仍有本任务子孙存活")
		}
		time.Sleep(5 * time.Millisecond)
	}
	if !procAlive(sentinel.Process.Pid) {
		t.Fatal("取消误伤无关自建哨兵")
	}
	fmt.Printf("mode=%s signal=%s exit=%d elapsed=%s children=%v sentinel=%d alive=true\n", mode, signalName, want, time.Since(start), pids, sentinel.Process.Pid)
}

func TestChildExitIsNotCancellation(t *testing.T) {
	bin, helper := buildRetryx(t), buildTaskHelper(t)
	for _, want := range []int{130, 143} {
		out, _, code := runRetryxBounded(t, 5*time.Second, bin, "--json", "-n", "2", "-d", "0", "--", helper, "exit", fmt.Sprint(want))
		env := decodeEnvelope(t, out)
		if code != want || env.OK || env.Error == nil || env.Error.Code != "retries_exhausted" ||
			env.Result == nil || len(env.Result.History) != 2 || env.Result.FinalExitCode != want {
			t.Fatalf("普通退出 %d 应正常重试，得到 %d %s", want, code, out)
		}
	}
}

func TestExecCancellationTerminatesOwnedTreeAndKeepsSentinel(t *testing.T) {
	bin, helper := buildRetryx(t), buildTaskHelper(t)
	for _, mode := range []string{"tree", "fast-parent"} {
		for _, name := range retryxRuntimeSignals() {
			t.Run(mode+"/"+name, func(t *testing.T) {
				ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
				defer cancel()
				cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestRetryxExecCancellationHelper$", "-test.v", "--", bin, helper, mode, name)
				cmd.Env = append(os.Environ(), "RETRYX_EXEC_CANCELLATION_HELPER=1")
				if out, err := cmd.CombinedOutput(); err != nil || ctx.Err() != nil {
					t.Fatalf("执行阶段真实信号门禁：%v context=%v\n%s", err, ctx.Err(), out)
				} else {
					t.Logf("%s", out)
				}
			})
		}
	}
}
