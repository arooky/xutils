package cli

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os/exec"
	"strings"
	"testing"
	"time"
)

// assertExecSignalReading 保持管道写端开启，检查真实子进程能在 EOF 前退出。
func assertExecSignalReading(t *testing.T, bin string, want int, send func(int) error) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, bin, "-")
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	pipe, err := cmd.StdinPipe()
	if err != nil {
		t.Fatal(err)
	}
	defer pipe.Close()
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	// 输入超过系统管道缓冲，写完说明子进程已经读取；保持写端开启。
	_, writeErr := io.WriteString(pipe, "127.0.0.1:1\n"+strings.Repeat(" \n", 1<<20))
	sigErr := send(cmd.Process.Pid)
	waitErr := cmd.Wait()
	var ee *exec.ExitError
	if writeErr != nil || sigErr != nil || !errors.As(waitErr, &ee) || ee.ExitCode() != want || stdout.Len() != 0 || stderr.String() != "portcheck: interrupted\n" {
		t.Fatalf("write=%v signal=%v wait=%v out=%q err=%q", writeErr, sigErr, waitErr, stdout.String(), stderr.String())
	}
	t.Logf("清单读取中断：exit=%d stdout=%q stderr=%q", ee.ExitCode(), stdout.String(), stderr.String())
}
