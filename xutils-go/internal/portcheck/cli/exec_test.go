package cli

import (
	"bytes"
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
	if got := strings.TrimSpace(out.String()); got != "portcheck 0.3.1" {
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
	if !strings.Contains(out.String(), "closed") {
		t.Errorf("stdout=%q", out.String())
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
	if !strings.Contains(out.String(), "open") {
		t.Errorf("stdout=%q", out.String())
	}
}
