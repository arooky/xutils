package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

// 私有控制台/信号只位于该测试子进程；不触及运行测试的用户控制台。
func TestWaitxExecCancellationHelper(t *testing.T) {
	if os.Getenv("WAITX_EXEC_CANCELLATION_HELPER") != "1" {
		return
	}
	index := 0
	for index < len(os.Args) && os.Args[index] != "--" {
		index++
	}
	args := os.Args[index+1:]
	bin, helper, mode, signalName := args[0], args[1], args[2], args[3]
	if err := prepareWaitxSignalConsole(); err != nil {
		t.Fatal(err)
	}
	dir := t.TempDir()
	pidfile := filepath.Join(dir, "pids.json")
	sentinel := exec.Command(helper, "worker")
	if err := sentinel.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() { _ = sentinel.Process.Kill(); _ = sentinel.Wait() }()
	cmd := exec.Command(bin, "--json", "--once", "file", ".", "--", helper, mode, pidfile)
	configureWaitxSignalProcess(cmd)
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
	if !taskProcessAlive(pids[0]) || !taskProcessAlive(pids[1]) {
		t.Fatal("发送取消前自建子孙必须存活")
	}
	start := time.Now()
	want, err := sendWaitxSignal(cmd.Process, signalName)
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
		t.Fatal("取消3秒后waitx仍存活")
	}
	var env output.Envelope
	if err := json.Unmarshal(stdout.Bytes(), &env); err != nil || env.OK || env.Result == nil || env.Result.Exec == nil || env.Result.Exec.ExitCode != want {
		t.Fatalf("取消JSON不完整：%v %s", err, stdout.String())
	}
	deadline = time.Now().Add(time.Second)
	for taskProcessAlive(pids[0]) || taskProcessAlive(pids[1]) {
		if time.Now().After(deadline) {
			t.Fatal("取消后仍有本任务子孙存活")
		}
		time.Sleep(5 * time.Millisecond)
	}
	if !taskProcessAlive(sentinel.Process.Pid) {
		t.Fatal("取消误伤无关自建哨兵")
	}
	fmt.Printf("mode=%s signal=%s exit=%d elapsed=%s children=%v sentinel=%d alive=true\n", mode, signalName, want, time.Since(start), pids, sentinel.Process.Pid)
}

func TestExecCancellationTerminatesOwnedTreeAndKeepsSentinel(t *testing.T) {
	bin, helper := buildWaitx(t), buildTaskHelper(t)
	for _, mode := range []string{"tree", "fast-parent"} {
		for _, name := range waitxRuntimeSignals() {
			t.Run(mode+"/"+name, func(t *testing.T) {
				ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
				defer cancel()
				cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestWaitxExecCancellationHelper$", "-test.v", "--", bin, helper, mode, name)
				cmd.Env = append(os.Environ(), "WAITX_EXEC_CANCELLATION_HELPER=1")
				if out, err := cmd.CombinedOutput(); err != nil || ctx.Err() != nil {
					t.Fatalf("执行阶段真实信号门禁：%v context=%v\n%s", err, ctx.Err(), out)
				} else {
					t.Logf("%s", out)
				}
			})
		}
	}
}

func TestNormalCommandKeepsBackgroundChildAndPreservesArguments(t *testing.T) {
	bin, helper := buildWaitx(t), buildTaskHelper(t)
	dir := t.TempDir()
	pidfile := filepath.Join(dir, "background.json")
	cmd := exec.Command(bin, "--once", "file", ".", "--", helper, "background", pidfile)
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("正常命令失败：%v %s", err, out)
	}
	data, err := os.ReadFile(pidfile)
	if err != nil {
		t.Fatal(err)
	}
	var pids []int
	if json.Unmarshal(data, &pids) != nil || len(pids) != 2 {
		t.Fatal("后台夹具无效")
	}
	child, err := os.FindProcess(pids[1])
	if err != nil {
		t.Fatal(err)
	}
	defer func() { _ = child.Kill(); _ = child.Release() }()
	if !taskProcessAlive(pids[1]) {
		t.Fatal("正常成功结束不得额外杀后台服务")
	}
	args := []string{"--completion", "pwsh", "a b", "中文", "$(touch never)", ";|&"}
	argv := append([]string{"--once", "file", ".", "--", helper, "echo"}, args...)
	out, err := exec.Command(bin, argv...).Output()
	if err != nil {
		t.Fatal(err)
	}
	var got []string
	if json.Unmarshal(out, &got) != nil || fmt.Sprint(got) != fmt.Sprint(args) {
		t.Fatalf("参数被重解释：%q", out)
	}
	cmd = exec.Command(bin, "--once", "file", ".", "--", helper, "stdin")
	cmd.Stdin = bytes.NewBufferString("stdin中文\x00data")
	out, err = cmd.Output()
	if err != nil || string(out) != "stdin中文\x00data" {
		t.Fatalf("后续命令stdin改变：%v %q", err, out)
	}
	cmd = exec.Command(bin, "--once", "pid", strconv.Itoa(pids[0]))
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("等待自建已退出进程：%v %s", err, out)
	}
}
