package cli

import (
	"bytes"
	"context"
	"errors"
	"github.com/xutils/xutils-go/internal/dnsx/core"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func buildCompletionCanary(t *testing.T) string {
	t.Helper()
	name := "canary"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	path := filepath.Join(t.TempDir(), name)
	cmd := exec.Command("go", "build", "-o", path, "./testdata/completioncanary")
	if b, e := cmd.CombinedOutput(); e != nil {
		t.Fatalf("%v %s", e, b)
	}
	return path
}
func TestCompletionStandaloneWithoutLookup(t *testing.T) {
	for _, args := range [][]string{{"--completion", "fish"}, {"--completion", "bash", "localhost"}, {"--json", "--completion", "pwsh"}, {"--completion", "bash", "--help"}, {"--completion", "bash", "--"}, {"--completion", "bash", "--completion", "bash"}} {
		var out, stderr bytes.Buffer
		code := run(args, &out, &stderr, nil, false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) { t.Fatal("补全访问DNS"); return nil, nil }}, nil)
		if code != 2 || out.Len() != 0 || stderr.Len() == 0 {
			t.Fatalf("%v %d %q %q", args, code, out.String(), stderr.String())
		}
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, stderr, code := runCLI("--completion", shell)
		if code != 0 || out == "" || stderr != "" {
			t.Fatalf("%s %d %q", shell, code, stderr)
		}
	}
}

type brokenResultWriter struct {
	short bool
	calls int
}

func (w *brokenResultWriter) Write(p []byte) (int, error) {
	w.calls++
	if w.short {
		return len(p) / 2, nil
	}
	return 0, errors.New("合成写入失败")
}
func TestEveryOwnOutputFailureReturnsOne(t *testing.T) {
	for _, short := range []bool{false, true} {
		for _, args := range [][]string{{"--help"}, {"--version"}, {"--completion", "bash"}, {"--json", "--unknown"}, {"--json"}, {"--type", "A", "localhost"}, {"--json", "--type", "A", "localhost"}} {
			out := &brokenResultWriter{short: short}
			var stderr bytes.Buffer
			code := run(args, out, &stderr, nil, false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
				return []net.IP{net.ParseIP("127.0.0.1")}, nil
			}}, nil)
			if code != 1 || out.calls != 1 || strings.Count(stderr.String(), "输出错误（io_error）") != 1 {
				t.Fatalf("%v short=%v -> %d calls%d %q", args, short, code, out.calls, stderr.String())
			}
		}
	}
}

func TestDefaultLookupFailureExplainsRecovery(t *testing.T) {
	for _, c := range []struct {
		err      error
		code     int
		fragment string
	}{{&net.DNSError{IsNotFound: true}, 4, "检查名称"}, {context.DeadlineExceeded, 124, "--timeout"}} {
		lookup := func(context.Context, string, string) ([]net.IP, error) { return nil, c.err }
		_, stderr, code := runInjected(lookup, "localhost")
		if code != c.code || !strings.Contains(stderr, c.fragment) {
			t.Fatalf("%d %q", code, stderr)
		}
		for _, flag := range []string{"-q", "--json"} {
			_, stderr, _ = runInjected(lookup, flag, "localhost")
			if stderr != "" {
				t.Fatalf("%s受人读诊断污染：%q", flag, stderr)
			}
		}
	}
}

func TestNormalReturnKeepsBorrowedOutputFileOpen(t *testing.T) {
	read, write, e := os.Pipe()
	if e != nil {
		t.Fatal(e)
	}
	defer read.Close()
	defer write.Close()
	var stderr bytes.Buffer
	code := run([]string{"--type", "A", "localhost"}, write, &stderr, nil, false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}}, nil)
	if code != 0 {
		t.Fatal(code, stderr.String())
	}
	if _, e = write.Write([]byte("sentinel")); e != nil {
		t.Fatalf("正常返回关闭了借用的结果句柄：%v", e)
	}
}

func TestNormalReturnKeepsBorrowedDiagnosticFileOpen(t *testing.T) {
	read, write, e := os.Pipe()
	if e != nil {
		t.Fatal(e)
	}
	defer read.Close()
	defer write.Close()
	var stdout bytes.Buffer
	code := run([]string{"--type", "A", "localhost"}, &stdout, write, nil, false, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("127.0.0.1")}, nil
	}}, nil)
	if code != 0 {
		t.Fatal(code, stdout.String())
	}
	if _, e = write.Write([]byte("sentinel")); e != nil {
		t.Fatalf("正常返回关闭了借用的诊断句柄：%v", e)
	}
}

func TestReleaseHelpDocumentsEveryExitCode(t *testing.T) {
	cmd := exec.Command(buildDnsx(t), "--help")
	out, err := cmd.Output()
	if err != nil {
		t.Fatal(err)
	}
	for _, entry := range []string{"退出码：", "\n  0 ", "\n  1 ", "\n  2 ", "\n  3 ", "\n  4 ", "\n  124 ", "\n  130 ", "\n  143 ", "io_error"} {
		if !strings.Contains(string(out), entry) {
			t.Errorf("发布帮助缺少退出码契约 %q", entry)
		}
	}
}
