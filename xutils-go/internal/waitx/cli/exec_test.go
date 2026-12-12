package cli

import (
	"bytes"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func buildWaitx(t *testing.T) string {
	t.Helper()
	if bin := os.Getenv("WAITX_TEST_BINARY"); bin != "" {
		if !filepath.IsAbs(bin) {
			t.Fatal("WAITX_TEST_BINARY 必须为绝对路径")
		}
		if _, err := os.Stat(bin); err != nil {
			t.Fatal(err)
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
	name := "waitx"
	if runtime.GOOS == "windows" {
		name = "waitx.exe"
	}
	binPath := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", binPath, "./cmd/waitx")
	cmd.Dir = modRoot
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build 失败：%v\n%s", err, out)
	}
	return binPath
}

func TestExec_Version(t *testing.T) {
	bin := buildWaitx(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version 应以退出码 0 结束：%v", err)
	}
	if got := strings.TrimSpace(out.String()); got != "waitx 0.11.0" {
		t.Errorf("--version = %q", got)
	}
}

func TestExec_OnceFile(t *testing.T) {
	bin := buildWaitx(t)
	cmd := exec.Command(bin, "--once", "file", ".")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--once file . 应成功：%v out=%s", err, out.String())
	}
	if !strings.Contains(out.String(), "ready") {
		t.Errorf("stdout=%q", out.String())
	}
}
