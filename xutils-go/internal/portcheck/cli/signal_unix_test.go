//go:build unix

package cli

import (
	"bytes"
	"errors"
	"net"
	"os"
	"os/exec"
	"syscall"
	"testing"
	"time"
)

func TestExecUnixSignals(t *testing.T) {
	bin := buildPortcheck(t)
	t.Run("SIGINT", func(t *testing.T) {
		assertProbeSignal(t, bin, syscall.SIGINT, 130, nil)
	})
	t.Run("SIGTERM", func(t *testing.T) {
		assertProbeSignal(t, bin, syscall.SIGTERM, 143, nil)
	})
	t.Run("SIGTERM-json", func(t *testing.T) {
		assertProbeSignal(t, bin, syscall.SIGTERM, 143, []string{"--json"})
	})
}

func assertProbeSignal(t *testing.T, bin string, sig syscall.Signal, want int, extra []string) {
	t.Helper()
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()

	args := []string{"--timeout", "30s", "--udp", "--no-color"}
	args = append(args, extra...)
	args = append(args, pc.LocalAddr().String())
	cmd := exec.Command(bin, args...)
	cmd.Env = append(os.Environ(), "NO_COLOR=1")
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	waitCh := make(chan error, 1)
	go func() { waitCh <- cmd.Wait() }()

	buf := make([]byte, 64)
	_ = pc.SetReadDeadline(time.Now().Add(5 * time.Second))
	n, _, rerr := pc.ReadFrom(buf)
	if rerr != nil {
		_ = cmd.Process.Kill()
		<-waitCh
		t.Fatalf("子进程未把探测包送到夹具：%v", rerr)
	}
	if n != 0 {
		_ = cmd.Process.Kill()
		<-waitCh
		t.Fatalf("子进程发出 %d 字节，期望 0", n)
	}

	if err := cmd.Process.Signal(sig); err != nil {
		_ = cmd.Process.Kill()
		<-waitCh
		t.Fatalf("发送 %v 失败：%v", sig, err)
	}

	var waitErr error
	select {
	case waitErr = <-waitCh:
	case <-time.After(2 * time.Second):
		_ = cmd.Process.Kill()
		<-waitCh
		t.Fatalf("%v 后进程仍阻塞在 UDP 读，未在 2s 内退出", sig)
	}

	var ee *exec.ExitError
	if !errors.As(waitErr, &ee) {
		t.Fatalf("%v 退出=%v，期望 %d；stdout=%q stderr=%q", sig, waitErr, want, stdout.Bytes(), stderr.Bytes())
	}
	if ee.ExitCode() != want {
		t.Fatalf("%v 退出码=%d，期望 %d；stdout=%q stderr=%q", sig, ee.ExitCode(), want, stdout.Bytes(), stderr.Bytes())
	}
	if cmd.ProcessState == nil || !cmd.ProcessState.Exited() {
		t.Fatal("子进程未退出")
	}
	if stdout.Len() != 0 {
		t.Fatalf("中断时 stdout 应为 0 字节，得到 %q", stdout.Bytes())
	}
	if len(extra) == 0 {
		if !bytes.Equal(stderr.Bytes(), []byte("portcheck: interrupted\n")) {
			t.Fatalf("stderr 字节=%q", stderr.Bytes())
		}
	} else if stderr.Len() != 0 {
		t.Fatalf("--json 中断时 stderr 应为 0 字节，得到 %q", stderr.Bytes())
	}
}

func TestExecUnixSignalReadingStdin(t *testing.T) {
	bin := buildPortcheck(t)
	for _, sig := range []syscall.Signal{syscall.SIGINT, syscall.SIGTERM} {
		t.Run(sig.String(), func(t *testing.T) {
			assertExecSignalReading(t, bin, 128+int(sig), func(pid int) error {
				return syscall.Kill(pid, sig)
			})
		})
	}
}
