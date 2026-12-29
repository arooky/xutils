package cli

import (
	"bytes"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/udptest"
)

func buildPortcheck(t *testing.T) string {
	t.Helper()
	// 专项验收可指定已构建的优化产物，所有进程测试复用同一工件，避免默认构建替代发布证据。
	if bin := os.Getenv("PORTCHECK_TEST_BINARY"); bin != "" {
		if !filepath.IsAbs(bin) {
			t.Fatal("PORTCHECK_TEST_BINARY 必须为绝对路径")
		}
		if st, err := os.Stat(bin); err != nil || st.IsDir() {
			t.Fatalf("优化产物不可用：%s，%v", bin, err)
		}
		return bin
	}
	goBin, err := exec.LookPath("go")
	if err != nil {
		t.Skipf("PATH 中无 go：%v", err)
	}
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	modRoot := filepath.Join(cwd, "..", "..", "..")
	name := "portcheck"
	if runtime.GOOS == "windows" {
		name = "portcheck.exe"
	}
	binPath := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", binPath, "./cmd/portcheck")
	cmd.Dir = modRoot
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build 失败：%v\n%s", err, out)
	}
	return binPath
}

func TestExec_Version(t *testing.T) {
	bin := buildPortcheck(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version 应以退出码 0 结束：%v", err)
	}
	if got := strings.TrimSpace(out.String()); got != "portcheck 0.5.0" {
		t.Errorf("--version = %q", got)
	}
}

func TestExec_ClosedPort(t *testing.T) {
	bin := buildPortcheck(t)
	cmd := exec.Command(bin, "127.0.0.1:1")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err := cmd.Run()
	if err == nil {
		t.Fatal("关闭端口应非 0")
	}
	ex, ok := err.(*exec.ExitError)
	if !ok || ex.ExitCode() != 1 {
		t.Fatalf("期望退出码 1，得到 %v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "refused") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_StdinBatchLocalhost(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	closed, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	closedAddr := closed.Addr().String()
	_ = closed.Close()

	bin := buildPortcheck(t)
	cmd := exec.Command(bin, "-q", "-")
	cmd.Stdin = strings.NewReader(ln.Addr().String() + "\r\n" + closedAddr + "\r\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err = cmd.Run()
	ex, ok := err.(*exec.ExitError)
	if !ok || ex.ExitCode() != 1 {
		t.Fatalf("混合批处理应 1：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if got := strings.ReplaceAll(out.String(), "\r\n", "\n"); got != "open\nrefused\n" {
		t.Fatalf("stdout=%q", out.String())
	}
}

// TestExec_StdinBatchBrokenPipe：stdout 读端在启动前就关闭，批处理以 io_error / 1 结束。
func TestExec_StdinBatchBrokenPipe(t *testing.T) {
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

	bin := buildPortcheck(t)
	addr := ln.Addr().String()
	for _, c := range []struct {
		name  string
		args  []string
		stdin string
	}{
		{"results", []string{"--json", "-"}, addr + "\n" + addr + "\n"},
		{"bad line", []string{"--json", "-"}, "bad\n"},
		{"empty", []string{"--json", "-"}, ""},
		{"long line", []string{"--json", "-"}, strings.Repeat("a", 1024*1024+1)},
		{"family conflict", []string{"--json", "--ipv4", "--ipv6", "-"}, ""},
		{"unknown flag", []string{"--json", "--unknown", "-"}, ""},
		{"missing flag value", []string{"--json", "-", "--timeout"}, ""},
		{"extra argument", []string{"--json", "-", "80"}, ""},
		{"invalid timeout", []string{"--json", "--timeout", "soon", "-"}, ""},
	} {
		t.Run(c.name, func(t *testing.T) {
			cmd := exec.Command(bin, c.args...)
			cmd.Stdin = strings.NewReader(c.stdin)
			cmd.Stdout = w
			var errb bytes.Buffer
			cmd.Stderr = &errb
			err := cmd.Run()
			ex, ok := err.(*exec.ExitError)
			if !ok || ex.ExitCode() != 1 {
				t.Fatalf("断管应退出 1：%v err=%q", err, errb.String())
			}
			if !strings.Contains(errb.String(), "portcheck: 输出错误（io_error）") {
				t.Fatalf("stderr=%q", errb.String())
			}
		})
	}
}

func TestExec_UDPEcho(t *testing.T) {
	addr := udptest.Start(t)
	bin := buildPortcheck(t)
	cmd := exec.Command(bin, "--udp", addr)
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("本机 UDP 应答桩应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "reply") {
		t.Errorf("stdout=%q", out.String())
	}
}
