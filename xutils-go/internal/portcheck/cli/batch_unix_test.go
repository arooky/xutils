//go:build unix

package cli

import (
	"bytes"
	"errors"
	"net"
	"os"
	"os/exec"
	"strings"
	"syscall"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/portcheck/core"
)

func TestBatchCancelSIGTERM(t *testing.T) {
	assertBatchCancel(t, syscall.SIGTERM, core.ExitSigTerm, false)
	assertBatchCancel(t, syscall.SIGTERM, core.ExitSigTerm, true)
}

// TestExecBatchUnixSignals 向批处理进程实发信号：第 1 个目标是静默 UDP 端口，
// 收到探测包后发信号；第 2 个目标不得收到任何数据报。
func TestExecBatchUnixSignals(t *testing.T) {
	bin := buildPortcheck(t)
	for _, c := range []struct {
		sig  syscall.Signal
		want int
	}{{syscall.SIGINT, 130}, {syscall.SIGTERM, 143}} {
		t.Run(c.sig.String(), func(t *testing.T) {
			first, err := net.ListenPacket("udp4", "127.0.0.1:0")
			if err != nil {
				t.Fatal(err)
			}
			defer first.Close()
			second, err := net.ListenPacket("udp4", "127.0.0.1:0")
			if err != nil {
				t.Fatal(err)
			}
			defer second.Close()

			cmd := exec.Command(bin, "--udp", "--timeout", "30s", "-q", "-")
			cmd.Stdin = strings.NewReader(first.LocalAddr().String() + "\n" + second.LocalAddr().String() + "\n")
			var stdout, stderr bytes.Buffer
			cmd.Stdout = &stdout
			cmd.Stderr = &stderr
			if err := cmd.Start(); err != nil {
				t.Fatal(err)
			}
			waitCh := make(chan error, 1)
			go func() { waitCh <- cmd.Wait() }()

			buf := make([]byte, 64)
			_ = first.SetReadDeadline(time.Now().Add(5 * time.Second))
			if _, _, rerr := first.ReadFrom(buf); rerr != nil {
				_ = cmd.Process.Kill()
				<-waitCh
				t.Fatalf("第 1 个目标未收到探测包：%v", rerr)
			}
			if err := cmd.Process.Signal(c.sig); err != nil {
				_ = cmd.Process.Kill()
				<-waitCh
				t.Fatal(err)
			}
			var waitErr error
			select {
			case waitErr = <-waitCh:
			case <-time.After(3 * time.Second):
				_ = cmd.Process.Kill()
				<-waitCh
				t.Fatalf("%v 后进程未在 3s 内退出", c.sig)
			}
			var ee *exec.ExitError
			if !errors.As(waitErr, &ee) || ee.ExitCode() != c.want {
				t.Fatalf("退出=%v，期望 %d；stdout=%q stderr=%q", waitErr, c.want, stdout.Bytes(), stderr.Bytes())
			}
			if stdout.Len() != 0 {
				t.Fatalf("被打断的目标不得写结果：%q", stdout.Bytes())
			}
			_ = second.SetReadDeadline(time.Now().Add(300 * time.Millisecond))
			if n, _, rerr := second.ReadFrom(buf); rerr == nil {
				t.Fatalf("取消后第 2 个目标仍收到 %d 字节探测", n)
			}
		})
	}
}

// TestExecBatchBrokenPipeNoSIGPIPE：stdout 读端已关闭时退出码为 1，而不是被 SIGPIPE 杀死。
func TestExecBatchBrokenPipeNoSIGPIPE(t *testing.T) {
	bin := buildPortcheck(t)
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	r, w, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	_ = r.Close()
	defer w.Close()

	addr := ln.Addr().String()
	cmd := exec.Command(bin, "-q", "-")
	cmd.Stdin = strings.NewReader(addr + "\n" + addr + "\n" + addr + "\n")
	cmd.Stdout = w
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	err = cmd.Run()
	var ee *exec.ExitError
	if !errors.As(err, &ee) || ee.ExitCode() != 1 {
		t.Fatalf("断管应退出 1（不得被信号结束）：%v stderr=%q", err, stderr.String())
	}
	if !strings.Contains(stderr.String(), "io_error") {
		t.Fatalf("stderr=%q", stderr.String())
	}
}
