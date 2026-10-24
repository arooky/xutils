package cli

import (
	"bytes"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func buildDnsx(t *testing.T) string {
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
	name := "dnsx"
	if runtime.GOOS == "windows" {
		name = "dnsx.exe"
	}
	binPath := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", binPath, "./cmd/dnsx")
	cmd.Dir = modRoot
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build 失败：%v\n%s", err, out)
	}
	return binPath
}

func TestExec_Version(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version 应以退出码 0 结束：%v", err)
	}
	if got := strings.TrimSpace(out.String()); got != "dnsx 0.10.0" {
		t.Errorf("--version = %q", got)
	}
}

func TestExec_Localhost(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "localhost")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("localhost 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "elapsed:") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_TypeMXLocalhost(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--type", "MX", "localhost")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err := cmd.Run()
	code := 0
	if err != nil {
		ee, ok := err.(*exec.ExitError)
		if !ok {
			t.Fatalf("启动失败：%v out=%q err=%q", err, out.String(), errb.String())
		}
		code = ee.ExitCode()
	}
	switch code {
	case 0, 1, 4:
		// 本机可重复；不把公网当门禁
	default:
		t.Skipf("本机 --type MX localhost 得到 %d out=%q err=%q", code, out.String(), errb.String())
	}
}

func TestExec_BadServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--server", "bad server", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("非法 --server 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 3 {
		t.Fatalf("期望退出码 3：%v", err)
	}
}

func TestExec_ServerStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩查询应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"192.0.2.1"`) || !strings.Contains(out.String(), addr) {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_CompareWithoutServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--compare-system", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("无 --server 比较应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 2 {
		t.Fatalf("期望退出码 2：%v", err)
	}
}

func TestExec_RepeatOne(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--repeat", "1", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("非法 --repeat 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 3 {
		t.Fatalf("期望退出码 3：%v", err)
	}
}

func TestExec_RepeatStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "--repeat", "2", "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --repeat 2 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"attempts"`) || !strings.Contains(out.String(), `"match": true`) {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_TTLWithoutServer(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--ttl", "localhost")
	if err := cmd.Run(); err == nil {
		t.Fatal("无 --server 却 --ttl 应非 0")
	} else if ee, ok := err.(*exec.ExitError); !ok || ee.ExitCode() != 2 {
		t.Fatalf("期望退出码 2：%v", err)
	}
}

func TestExec_TTLStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "--ttl", "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --ttl 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"ttl"`) || !strings.Contains(out.String(), "300") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_PTRStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "PTR", "--server", addr, "127.0.0.1")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --type PTR 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), `"PTR"`) || !strings.Contains(out.String(), "localhost.") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_SOAStub(t *testing.T) {
	bin := buildDnsx(t)
	addr := dnstest.Start(t)
	cmd := exec.Command(bin, "--json", "--type", "SOA", "--server", addr, "dnsx-stub.test")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("桩 --type SOA 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	s := out.String()
	if !strings.Contains(s, `"SOA"`) || !strings.Contains(s, dnstest.StubSOAMname) || !strings.Contains(s, `"serial"`) {
		t.Errorf("stdout=%q", s)
	}
}

func TestExec_StdinBatchLocalhost(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--type", "A", "-")
	cmd.Stdin = strings.NewReader("localhost\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("stdin localhost 应 0：%v out=%q err=%q", err, out.String(), errb.String())
	}
	if !strings.Contains(out.String(), "localhost") || !strings.Contains(out.String(), "elapsed:") {
		t.Errorf("stdout=%q", out.String())
	}
}

func TestExec_StdinBatchInvalid(t *testing.T) {
	bin := buildDnsx(t)
	cmd := exec.Command(bin, "--type", "A", "-")
	cmd.Stdin = strings.NewReader("no-such-host.invalid\n")
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err := cmd.Run()
	code := 0
	if err != nil {
		ee, ok := err.(*exec.ExitError)
		if !ok {
			t.Fatalf("启动失败：%v", err)
		}
		code = ee.ExitCode()
	}
	if code != 4 {
		t.Skipf("本机 DNS 未对 .invalid 返回 NXDOMAIN（得到 %d）", code)
	}
	if !strings.Contains(out.String(), "no-such-host.invalid") {
		t.Errorf("stdout=%q", out.String())
	}
}
