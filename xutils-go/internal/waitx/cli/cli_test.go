package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, false)
	return out.String(), errb.String(), exit
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{"waitx --once file .", "waitx --timeout 30s file ./ready.txt", "waitx --once tcp 127.0.0.1:1", "waitx --json --once file ."} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "waitx 0.1.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestUsageErrors(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		errc string
	}{
		{"missing args", []string{}, core.ExitUsage, core.CodeUsageError},
		{"bad kind", []string{"port", "x"}, core.ExitUsage, core.CodeUsageError},
		{"extra args", []string{"file", ".", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"bad duration", []string{"--timeout", "xyz", "file", "."}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"neg timeout", []string{"--timeout", "-1s", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"zero interval", []string{"--interval", "0s", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"contains tcp", []string{"--contains", "x", "tcp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"empty contains", []string{"--contains", "", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"expect on file", []string{"--expect-status", "200", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"insecure on file", []string{"--insecure", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"bad tcp", []string{"tcp", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad http", []string{"http", "localhost:80"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"insecure http scheme", []string{"--insecure", "http", "http://127.0.0.1/"}, core.ExitUsage, core.CodeUsageError},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			args := append([]string{"--json"}, c.args...)
			out, _, exit := runCLI(args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d stderr/out=%s", exit, c.code, out)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatalf("json: %v %s", err, out)
			}
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errc {
				t.Fatalf("envelope=%+v", env)
			}
		})
	}
}

func TestQuietSuppressesProgress(t *testing.T) {
	_, errb, exit := runCLI("-q", "--once", "file", ".")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(errb, "waitx:") {
		t.Errorf("quiet 不应有进度：%q", errb)
	}
}

func TestJSONTimeoutFileMissing(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "no-such-waitx-file")
	out, _, exit := runCLI("--json", "--timeout", "50ms", "--interval", "10ms", "file", missing)
	if exit != core.ExitTimeout {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeTimeout {
		t.Fatalf("%+v", env)
	}
	if env.Result == nil || env.Result.Satisfied || env.Result.Attempts < 1 {
		t.Fatalf("result=%+v", env.Result)
	}
}

func TestFileContainsViaCLI(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte("Application started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("--once", "--contains", "Application started", "file", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, "ready") {
		t.Errorf("stdout=%q", out)
	}
}
