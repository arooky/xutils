package cli

import (
	"bytes"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

const (
	readyBound = 5 * time.Second
	deadBound  = 3 * time.Second
)

func TestRun_ProcessTreeKill(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)
	pidFile := filepath.Join(t.TempDir(), "pids")
	cmd := exec.Command(bin, "-n", "1", "--timeout", "1s", "--", h, "-spawn-hang", "-pidfile", pidFile)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	parent, child, done := waitReady(t, cmd, pidFile, &stderr)
	if !procAlive(parent) || !procAlive(child) {
		t.Fatalf("pidfile 已发布但观察时进程已退出 parent=%d alive=%v child=%d alive=%v stderr=%s",
			parent, procAlive(parent), child, procAlive(child), stderr.String())
	}
	exit := waitCmd(t, cmd, done, 5*time.Second)
	if exit != 124 {
		t.Fatalf("期望 124，得到 %d stderr=%s stdout=%s", exit, stderr.String(), stdout.String())
	}
	waitDead(t, parent, child)
}

func TestRun_ProcessTreeCancel(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)
	pidFile := filepath.Join(t.TempDir(), "pids")
	cmd := exec.Command(bin, "-n", "1", "--timeout", "20s", "--", h, "-spawn-hang", "-pidfile", pidFile)
	prepareCancelTarget(cmd)
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	parent, child, done := waitReady(t, cmd, pidFile, &stderr)
	if !procAlive(parent) || !procAlive(child) {
		t.Fatalf("取消前进程树应存活 parent=%d child=%d stderr=%s", parent, child, stderr.String())
	}
	if err := interruptProcess(cmd.Process); err != nil {
		t.Fatalf("只向本任务 retryx 发中断失败：%v", err)
	}
	exit := waitCmd(t, cmd, done, 5*time.Second)
	if exit != 130 {
		t.Fatalf("取消期望 130，得到 %d stderr=%s", exit, stderr.String())
	}
	waitDead(t, parent, child)
}

// waitReady 在有界时间内等待原子 pidfile。Wait 只启动一次，完成通道交给调用方。
func waitReady(t *testing.T, cmd *exec.Cmd, pidFile string, stderr *bytes.Buffer) (parent, child int, done <-chan error) {
	t.Helper()
	ch := make(chan error, 1)
	go func() { ch <- cmd.Wait() }()
	t.Cleanup(func() {
		if cmd.Process != nil {
			_ = cmd.Process.Kill()
		}
	})
	deadline := time.Now().Add(readyBound)
	for {
		if p, c, ok := readReadyPIDs(pidFile); ok {
			return p, c, ch
		}
		select {
		case err := <-ch:
			t.Fatalf("%s", classifyNotReady(err, stderr.String()))
			return 0, 0, nil
		default:
		}
		if time.Now().After(deadline) {
			_ = cmd.Process.Kill()
			<-ch
			t.Fatalf("就绪等待超过 %s 仍无完整 pidfile（有界）。stderr=%s", readyBound, stderr.String())
			return 0, 0, nil
		}
		time.Sleep(5 * time.Millisecond)
	}
}

func waitCmd(t *testing.T, cmd *exec.Cmd, done <-chan error, bound time.Duration) int {
	t.Helper()
	select {
	case err := <-done:
		return exitCode(err)
	case <-time.After(bound):
		_ = cmd.Process.Kill()
		t.Fatalf("等待 retryx 退出超过 %s", bound)
		return -1
	}
}

func waitDead(t *testing.T, parent, child int) {
	t.Helper()
	deadline := time.Now().Add(deadBound)
	for {
		pa, ca := procAlive(parent), procAlive(child)
		if !pa && !ca {
			return
		}
		if time.Now().After(deadline) {
			if pa {
				_ = killPID(parent)
				t.Errorf("父进程 %d 在 %s 内仍存活", parent, deadBound)
			}
			if ca {
				_ = killPID(child)
				t.Errorf("孙子进程 %d 在 %s 内仍存活（进程树未杀净）", child, deadBound)
			}
			return
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func readReadyPIDs(path string) (parent, child int, ok bool) {
	data, err := os.ReadFile(path)
	if err != nil {
		return 0, 0, false
	}
	fields := strings.Fields(string(data))
	if len(fields) != 2 {
		return 0, 0, false
	}
	parent, err1 := strconv.Atoi(fields[0])
	child, err2 := strconv.Atoi(fields[1])
	if err1 != nil || err2 != nil || parent <= 0 || child <= 0 {
		return 0, 0, false
	}
	return parent, child, true
}

func classifyNotReady(err error, stderr string) string {
	switch {
	case strings.Contains(stderr, "写入 pidfile"):
		return fmt.Sprintf("pidfile 写入失败：%v stderr=%s", err, stderr)
	case strings.Contains(stderr, "启动孙进程"):
		return fmt.Sprintf("夹具未能创建孙进程：%v stderr=%s", err, stderr)
	default:
		return fmt.Sprintf("夹具未就绪（进程在 pidfile 发布前退出）：%v stderr=%s", err, stderr)
	}
}

func exitCode(err error) int {
	if err == nil {
		return 0
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return ee.ExitCode()
	}
	return -1
}

// 以已收到失败预告作为就绪握手，不靠延长sleep猜测调度阶段。
func TestExec_CancelDuringDelay(t *testing.T) {
	bin, h := buildRetryx(t), buildHelper(t)
	cmd := exec.Command(bin, "-n", "3", "-d", "30s", "--", h, "-echo-env", "-exit", "1")
	prepareCancelTarget(cmd)
	progress := &retryProgressHandshake{ready: make(chan struct{})}
	var out bytes.Buffer
	cmd.Stdout, cmd.Stderr = &out, progress
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	t.Cleanup(func() { _ = cmd.Process.Kill() })
	select {
	case <-progress.ready:
	case err := <-done:
		t.Fatalf("预告前退出：%v", err)
	case <-time.After(readyBound):
		t.Fatal("未收到失败预告")
	}
	if err := interruptProcess(cmd.Process); err != nil {
		t.Fatal(err)
	}
	if code := waitCmd(t, cmd, done, 5*time.Second); code != 130 {
		t.Fatalf("延迟取消exit=%d", code)
	}
	if strings.Count(out.String(), "RETRYX_ATTEMPT=") != 1 || !strings.Contains(out.String(), "RETRYX_ATTEMPT=1") {
		t.Fatalf("取消后又spawn：%s", out.String())
	}
}

type retryProgressHandshake struct {
	mu    sync.Mutex
	data  bytes.Buffer
	ready chan struct{}
	once  sync.Once
}

func (w *retryProgressHandshake) Write(b []byte) (int, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	n, err := w.data.Write(b)
	if strings.Contains(w.data.String(), "retrying in") {
		w.once.Do(func() { close(w.ready) })
	}
	return n, err
}
