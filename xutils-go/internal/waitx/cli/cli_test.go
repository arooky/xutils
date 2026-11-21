package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/core"
	"github.com/xutils/xutils-go/internal/waitx/output"
)

func exitArgv(code int) []string {
	if runtime.GOOS == "windows" {
		return []string{"cmd", "/c", fmt.Sprintf("exit %d", code)}
	}
	return []string{"sh", "-c", fmt.Sprintf("exit %d", code)}
}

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
	for _, s := range []string{
		"waitx --once file .",
		"waitx --timeout 30s file ./ready.txt",
		"waitx --once tcp 127.0.0.1:1",
		"waitx --json --once file .",
		"waitx --once file . -- hostname",
		"waitx --invert --once file ./gone.txt",
		"waitx --invert --once file .",
		"waitx --once pid 999999",
		fmt.Sprintf("waitx --once pid %d", os.Getpid()),
		"waitx --once --method HEAD http http://127.0.0.1:1/",
		"waitx --once --header X-Waitx:1 http http://127.0.0.1:1/",
		"waitx --once unix ./no-such-waitx.sock",
		"waitx --once name no-such-waitx-proc-xyz",
		"waitx --invert --once name no-such-waitx-proc-xyz",
		"waitx --once --timeout 2s udp 127.0.0.1:1",
		"waitx --once --timeout 2s udp 127.0.0.1 1",
		"waitx --invert --once --timeout 2s udp 127.0.0.1:1",
		"waitx --once --user waitx:secret http http://127.0.0.1:1/",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "waitx 0.9.2" {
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
		{"dash without command", []string{"file", ".", "--"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"bad duration", []string{"--timeout", "xyz", "file", "."}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"neg timeout", []string{"--timeout", "-1s", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"zero interval", []string{"--interval", "0s", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"contains tcp", []string{"--contains", "x", "tcp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"contains pid", []string{"--contains", "x", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"empty contains", []string{"--contains", "", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"expect on file", []string{"--expect-status", "200", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"expect on pid", []string{"--expect-status", "200", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"insecure on file", []string{"--insecure", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"insecure on pid", []string{"--insecure", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"bad tcp", []string{"tcp", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad http", []string{"http", "localhost:80"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad pid", []string{"pid", "0"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad pid plus", []string{"pid", "+1"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"insecure http scheme", []string{"--insecure", "http", "http://127.0.0.1/"}, core.ExitUsage, core.CodeUsageError},
		{"method on file", []string{"--method", "HEAD", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"method on tcp", []string{"--method", "GET", "tcp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"method on pid", []string{"--method", "HEAD", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"header on file", []string{"--header", "X-Waitx:1", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"header on tcp", []string{"--header", "X-Waitx:1", "tcp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"header on pid", []string{"--header", "X-Waitx:1", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"contains unix", []string{"--contains", "x", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"expect on unix", []string{"--expect-status", "200", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"insecure on unix", []string{"--insecure", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"method on unix", []string{"--method", "HEAD", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"header on unix", []string{"--header", "X-Waitx:1", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"empty unix path", []string{"unix", ""}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"blank unix path", []string{"unix", "   "}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"contains name", []string{"--contains", "x", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"expect on name", []string{"--expect-status", "200", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"insecure on name", []string{"--insecure", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"method on name", []string{"--method", "HEAD", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"header on name", []string{"--header", "X-Waitx:1", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"empty name", []string{"name", ""}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"blank name", []string{"name", "   "}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"contains udp", []string{"--contains", "x", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"expect on udp", []string{"--expect-status", "200", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"insecure on udp", []string{"--insecure", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"method on udp", []string{"--method", "HEAD", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"header on udp", []string{"--header", "X-Waitx:1", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"user on file", []string{"--user", "waitx:secret", "file", "."}, core.ExitUsage, core.CodeUsageError},
		{"user on tcp", []string{"--user", "waitx:secret", "tcp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"user on pid", []string{"--user", "waitx:secret", "pid", "1"}, core.ExitUsage, core.CodeUsageError},
		{"user on unix", []string{"--user", "waitx:secret", "unix", "./no-such-waitx.sock"}, core.ExitUsage, core.CodeUsageError},
		{"user on name", []string{"--user", "waitx:secret", "name", "waitx"}, core.ExitUsage, core.CodeUsageError},
		{"user on udp", []string{"--user", "waitx:secret", "udp", "127.0.0.1:1"}, core.ExitUsage, core.CodeUsageError},
		{"user missing colon", []string{"--user", "nocolon", "http", "http://127.0.0.1/"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"user empty name", []string{"--user", ":secret", "http", "http://127.0.0.1/"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bad udp hostport", []string{"udp", "localhost"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"udp extra args", []string{"udp", "127.0.0.1", "1", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown method", []string{"--method", "POST", "http", "http://127.0.0.1/"}, core.ExitUsage, core.CodeUsageError},
		{"empty method", []string{"--method", "", "http", "http://127.0.0.1/"}, core.ExitUsage, core.CodeUsageError},
		{"empty header name", []string{"--header", ":value", "http", "http://127.0.0.1/"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"header missing colon", []string{"--header", "nocolon", "http", "http://127.0.0.1/"}, core.ExitInvalidInput, core.CodeInvalidInput},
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

func TestExecAfterReady(t *testing.T) {
	t.Run("not ready does not spawn", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "tcp", "127.0.0.1:1", "--", "hostname")
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("探测失败不应有命令 stdout：%q", out)
		}
	})

	t.Run("timeout does not spawn", func(t *testing.T) {
		missing := filepath.Join(t.TempDir(), "no-such-waitx-file")
		out, _, exit := runCLI("--timeout", "50ms", "--interval", "10ms", "file", missing, "--", "hostname")
		if exit != core.ExitTimeout {
			t.Fatalf("exit=%d out=%q", exit, out)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("超时应不 spawn：%q", out)
		}
	})

	t.Run("command not found", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "file", ".", "--", "nonexist-waitx-cmd-xyz")
		if exit != core.ExitNotFound {
			t.Fatalf("应为 127，得到 %d stderr=%s stdout=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
			t.Fatalf("%+v", env)
		}
		if env.Result == nil || !env.Result.Satisfied || env.Result.Exec == nil || env.Result.Exec.ExitCode != 127 {
			t.Fatalf("result=%+v", env.Result)
		}
	})

	t.Run("passthrough non-zero", func(t *testing.T) {
		args := append([]string{"--once", "file", ".", "--"}, exitArgv(7)...)
		_, _, exit := runCLI(args...)
		if exit != 7 {
			t.Fatalf("应为透传 7，得到 %d", exit)
		}
	})

	t.Run("json hostname", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "file", ".", "--", "hostname")
		if exit != 0 {
			t.Fatalf("exit=%d stderr=%q stdout=%q", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatalf("json: %v %s", err, out)
		}
		if !env.OK || env.Version != "0.9.2" || env.Result == nil || env.Result.Exec == nil {
			t.Fatalf("envelope=%+v", env)
		}
		if env.Result.Exec.ExitCode != 0 || len(env.Result.Exec.Argv) != 1 || env.Result.Exec.Argv[0] != "hostname" {
			t.Fatalf("exec=%+v", env.Result.Exec)
		}
		if strings.TrimSpace(errb) == "" {
			t.Errorf("hostname 在 --json 下应走 stderr：%q", errb)
		}
	})
}

func TestInvertOnceFile(t *testing.T) {
	t.Run("missing is success", func(t *testing.T) {
		p := filepath.Join(t.TempDir(), "gone.txt")
		out, _, exit := runCLI("--json", "--invert", "--once", "file", p)
		if exit != 0 {
			t.Fatalf("exit=%d out=%s", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || !env.Result.Satisfied || !env.Result.Invert {
			t.Fatalf("%+v", env)
		}
		if env.Result.LastMessage != "not found" {
			t.Errorf("last_message=%q", env.Result.LastMessage)
		}
	})

	t.Run("existing dir is not ready", func(t *testing.T) {
		_, errb, exit := runCLI("--invert", "--once", "file", ".")
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d err=%q", exit, errb)
		}
	})

	t.Run("empty file is success", func(t *testing.T) {
		p := filepath.Join(t.TempDir(), "empty.txt")
		if err := os.WriteFile(p, nil, 0o644); err != nil {
			t.Fatal(err)
		}
		out, _, exit := runCLI("--json", "--invert", "--once", "file", p)
		if exit != 0 {
			t.Fatalf("exit=%d out=%s", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.LastMessage != "empty" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("nonempty file is not ready", func(t *testing.T) {
		p := filepath.Join(t.TempDir(), "full.txt")
		if err := os.WriteFile(p, []byte("x"), 0o644); err != nil {
			t.Fatal(err)
		}
		_, _, exit := runCLI("--invert", "--once", "file", p)
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d", exit)
		}
	})

	t.Run("tcp closed is success", func(t *testing.T) {
		_, _, exit := runCLI("--invert", "--once", "tcp", "127.0.0.1:1")
		if exit != 0 {
			t.Fatalf("关闭端口 invert 应 0，得到 %d", exit)
		}
	})

	t.Run("exec after invert missing", func(t *testing.T) {
		p := filepath.Join(t.TempDir(), "gone.txt")
		out, errb, exit := runCLI("--invert", "--once", "file", p, "--", "hostname")
		if exit != 0 {
			t.Fatalf("exit=%d stderr=%q stdout=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})

	t.Run("existing does not spawn", func(t *testing.T) {
		out, _, exit := runCLI("--invert", "--once", "file", ".", "--", "hostname")
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d", exit)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("不满足不应 spawn：%q", out)
		}
	})

	t.Run("http expected status is not ready", func(t *testing.T) {
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			w.WriteHeader(http.StatusOK)
		}))
		defer srv.Close()
		_, _, exit := runCLI("--invert", "--once", "http", srv.URL)
		if exit != core.ExitNotReady {
			t.Fatalf("2xx invert 应 1，得到 %d", exit)
		}
	})

	t.Run("http down is success", func(t *testing.T) {
		srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			w.WriteHeader(http.StatusOK)
		}))
		u := srv.URL
		srv.Close()
		_, _, exit := runCLI("--invert", "--once", "http", u)
		if exit != 0 {
			t.Fatalf("服务已关 invert 应 0，得到 %d", exit)
		}
	})
}

func TestOncePid(t *testing.T) {
	t.Run("missing json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "pid", "999999")
		if exit != 0 {
			t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Kind != "pid" || env.Result.Target != "999999" {
			t.Fatalf("%+v", env)
		}
		if !env.Result.Satisfied || env.Result.Invert || env.Result.LastMessage != "not found" {
			t.Fatalf("%+v", env.Result)
		}
	})

	t.Run("self is not ready", func(t *testing.T) {
		self := fmt.Sprintf("%d", os.Getpid())
		_, errb, exit := runCLI("--once", "pid", self)
		if exit != core.ExitNotReady {
			t.Fatalf("自身 pid 应 1，得到 %d err=%q", exit, errb)
		}
	})

	t.Run("invert missing is not ready", func(t *testing.T) {
		_, _, exit := runCLI("--invert", "--once", "pid", "999999")
		if exit != core.ExitNotReady {
			t.Fatalf("不存在 pid invert 应 1，得到 %d", exit)
		}
	})

	t.Run("invert self is success", func(t *testing.T) {
		self := fmt.Sprintf("%d", os.Getpid())
		out, _, exit := runCLI("--json", "--invert", "--once", "pid", self)
		if exit != 0 {
			t.Fatalf("自身 pid invert 应 0，得到 %d out=%s", exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || !env.Result.Invert || env.Result.LastMessage != "alive" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("exec after missing pid", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "pid", "999999", "--", "hostname")
		if exit != 0 {
			t.Fatalf("exit=%d stderr=%q stdout=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})
}

func TestHTTPMethodHeaderViaCLI(t *testing.T) {
	var gotMethod, gotHeader string
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		gotMethod = r.Method
		gotHeader = r.Header.Get("X-Waitx")
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()

	t.Run("default GET compatible", func(t *testing.T) {
		gotMethod, gotHeader = "", ""
		out, errb, exit := runCLI("--json", "--once", "http", srv.URL)
		if exit != 0 {
			t.Fatalf("缺省 GET 应 0，得到 %d err=%q out=%s", exit, errb, out)
		}
		if gotMethod != http.MethodGet {
			t.Errorf("缺省方法应为 GET，得到 %s", gotMethod)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Version != "0.9.2" || env.Result == nil || env.Result.Kind != "http" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("HEAD with header", func(t *testing.T) {
		gotMethod, gotHeader = "", ""
		out, errb, exit := runCLI("--json", "--once", "--method", "HEAD", "--header", "X-Waitx:1", "--header", "X-Waitx:2", "http", srv.URL)
		if exit != 0 {
			t.Fatalf("HEAD 应 0，得到 %d err=%q out=%s", exit, errb, out)
		}
		if gotMethod != http.MethodHead {
			t.Errorf("方法应为 HEAD，得到 %s", gotMethod)
		}
		if gotHeader != "1" {
			t.Errorf("Header.Get 取第一个：X-Waitx=%q", gotHeader)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || !env.Result.Satisfied {
			t.Fatalf("%+v", env)
		}
	})
}

func TestHTTPUserErrorDoesNotEchoInput(t *testing.T) {
	const secret = "synthetic-waitx-password-without-colon"
	for _, prefix := range [][]string{nil, {"--json"}, {"-vv"}, {"-vv", "--json"}} {
		args := append(append([]string(nil), prefix...), "--once", "--user", secret, "http", "http://127.0.0.1:1/")
		out, errb, exit := runCLI(args...)
		if exit != core.ExitInvalidInput || strings.Contains(out+errb, secret) {
			t.Errorf("凭据格式错误不得回显输入：exit=%d stdout=%q stderr=%q", exit, out, errb)
		}
		if strings.Contains(strings.Join(prefix, " "), "--json") {
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput {
				t.Fatalf("错误 envelope=%+v err=%v", env, err)
			}
		} else if out != "" {
			t.Errorf("人类错误 stdout 应为空：%q", out)
		}
	}
}

func TestHTTPBasicAuthViaCLI(t *testing.T) {
	const user, pass = "waitx", "s3cr3t-waitx-pw"
	var gotUser, gotPass string
	var gotOK bool
	var gotMethod, gotHeader string
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		gotMethod = r.Method
		gotHeader = r.Header.Get("X-Waitx")
		gotUser, gotPass, gotOK = r.BasicAuth()
		if !gotOK || gotUser != user || gotPass != pass {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()

	assertNoPass := func(t *testing.T, chunks ...string) {
		t.Helper()
		for _, c := range chunks {
			if strings.Contains(c, pass) {
				t.Errorf("不得出现明文密码：%q", c)
			}
		}
	}

	t.Run("with user ready", func(t *testing.T) {
		gotUser, gotPass, gotOK = "", "", false
		out, errb, exit := runCLI("-v", "--json", "--once", "--user", user+":"+pass, "http", srv.URL)
		if exit != 0 {
			t.Fatalf("正确 --user 应 0，得到 %d err=%q out=%s", exit, errb, out)
		}
		if !gotOK || gotUser != user || gotPass != pass {
			t.Errorf("桩应收到 Basic user=%q pass=%q ok=%v", gotUser, gotPass, gotOK)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Version != "0.9.2" || env.Result == nil || env.Result.Kind != "http" || !env.Result.Satisfied {
			t.Fatalf("%+v", env)
		}
		assertNoPass(t, out, errb)
		raw, _ := json.Marshal(env)
		assertNoPass(t, string(raw))
	})

	t.Run("verbose does not print password", func(t *testing.T) {
		out, errb, exit := runCLI("-vv", "--once", "--user", user+":"+pass, "http", srv.URL)
		if exit != 0 {
			t.Fatalf("-vv --user 应 0，得到 %d err=%q out=%q", exit, errb, out)
		}
		assertNoPass(t, out, errb)
		if !strings.Contains(errb, user) {
			t.Errorf("-v 可打 username，stderr=%q", errb)
		}
	})

	t.Run("without user once fails", func(t *testing.T) {
		gotOK = true
		out, errb, exit := runCLI("--once", "http", srv.URL)
		if exit != core.ExitNotReady {
			t.Fatalf("无 --user --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if gotOK {
			t.Errorf("无 --user 不应带 Basic")
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		assertNoPass(t, out, errb)
	})

	t.Run("HEAD header user combo", func(t *testing.T) {
		gotMethod, gotHeader, gotOK = "", "", false
		out, errb, exit := runCLI("--json", "--once", "--method", "HEAD", "--header", "X-Waitx:1", "--user", user+":"+pass, "http", srv.URL)
		if exit != 0 {
			t.Fatalf("组合应 0，得到 %d err=%q out=%s", exit, errb, out)
		}
		if gotMethod != http.MethodHead {
			t.Errorf("方法应为 HEAD，得到 %s", gotMethod)
		}
		if gotHeader != "1" {
			t.Errorf("X-Waitx=%q", gotHeader)
		}
		if !gotOK || gotUser != user {
			t.Errorf("Basic user=%q ok=%v", gotUser, gotOK)
		}
		assertNoPass(t, out, errb)
	})

	t.Run("invert without user is success", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "http", srv.URL)
		if exit != 0 {
			t.Fatalf("无凭证 401 invert 应 0，得到 %d err=%q out=%q", exit, errb, out)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
		assertNoPass(t, out, errb)
	})

	t.Run("with user then exec", func(t *testing.T) {
		out, errb, exit := runCLI("--once", "--user", user+":"+pass, "http", srv.URL, "--", "hostname")
		if exit != 0 {
			t.Fatalf("探测成功后 exec 应 0，得到 %d err=%q out=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
		assertNoPass(t, out, errb)
	})
}

func TestNameKindOnce(t *testing.T) {
	const missing = "no-such-waitx-proc-xyz"

	t.Run("missing json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "name", missing)
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Version != "0.9.2" || env.Result == nil || env.Error == nil {
			t.Fatalf("%+v", env)
		}
		if env.Result.Kind != "name" || env.Result.Target != missing || env.Result.Satisfied || env.Result.LastMessage != "not found" {
			t.Fatalf("result=%+v", env.Result)
		}
		if env.Error.Code != core.CodeNotReady {
			t.Fatalf("error=%+v", env.Error)
		}
	})

	t.Run("self process exists", func(t *testing.T) {
		self := filepath.Base(os.Args[0])
		out, errb, exit := runCLI("--once", "name", self)
		if exit != 0 {
			t.Fatalf("自身进程名 %q --once 应 0，得到 %d out=%q err=%q", self, exit, out, errb)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("invert self process fails", func(t *testing.T) {
		self := filepath.Base(os.Args[0])
		out, errb, exit := runCLI("--invert", "--once", "name", self)
		if exit != core.ExitNotReady {
			t.Fatalf("自身进程名 invert --once 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != "" {
			t.Errorf("失败时 stdout 应空：%q", out)
		}
		if !strings.Contains(errb, "alive") {
			t.Errorf("stderr=%q", errb)
		}
	})

	t.Run("missing does not spawn", func(t *testing.T) {
		out, _, exit := runCLI("--once", "name", missing, "--", "hostname")
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d out=%q", exit, out)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("探测失败不应 spawn：%q", out)
		}
	})

	t.Run("invert missing then exec", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "name", missing, "--", "hostname")
		if exit != 0 {
			t.Fatalf("exit=%d stderr=%q stdout=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})
}

func startUDPEcho(t *testing.T) string {
	t.Helper()
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Skipf("本机无法监听 UDP：%v", err)
	}
	t.Cleanup(func() { _ = pc.Close() })
	go func() {
		buf := make([]byte, 2048)
		for {
			n, from, rerr := pc.ReadFrom(buf)
			if rerr != nil {
				return
			}
			_, _ = pc.WriteTo(buf[:n], from)
		}
	}()
	return pc.LocalAddr().String()
}

func TestUDPKindOnce(t *testing.T) {
	t.Run("closed json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "--timeout", "2s", "udp", "127.0.0.1:1")
		if exit != core.ExitNotReady {
			t.Fatalf("关闭 UDP --once 应 1，得到 %d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Version != "0.9.2" || env.Result == nil || env.Error == nil {
			t.Fatalf("%+v", env)
		}
		if env.Result.Kind != "udp" || env.Result.Target != "127.0.0.1:1" || env.Result.Satisfied {
			t.Fatalf("result=%+v", env.Result)
		}
		if env.Error.Code != core.CodeNotReady {
			t.Fatalf("error=%+v", env.Error)
		}
		if env.Result.LastMessage == "" {
			t.Fatal("last_message 不应空")
		}
	})

	t.Run("host port form", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--once", "--timeout", "2s", "udp", "127.0.0.1", "1")
		if exit != core.ExitNotReady {
			t.Fatalf("双参数关闭 UDP 应 1，得到 %d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || env.Result.Target != "127.0.0.1:1" {
			t.Fatalf("双参数应规范化 target：%+v", env.Result)
		}
	})

	t.Run("echo stub replied", func(t *testing.T) {
		addr := startUDPEcho(t)
		out, errb, exit := runCLI("--json", "--once", "--timeout", "2s", "udp", addr)
		if exit != 0 {
			t.Fatalf("应答桩应 0，得到 %d err=%q out=%s", exit, errb, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Result == nil || env.Result.Kind != "udp" || !env.Result.Satisfied || env.Result.LastMessage != "replied" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("invert closed is success", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "--timeout", "2s", "udp", "127.0.0.1:1")
		if exit != 0 {
			t.Fatalf("关闭 UDP invert 应 0，得到 %d err=%q out=%q", exit, errb, out)
		}
		if !strings.Contains(out, "ready") {
			t.Errorf("stdout=%q", out)
		}
	})

	t.Run("echo stub invert fails", func(t *testing.T) {
		addr := startUDPEcho(t)
		out, errb, exit := runCLI("--invert", "--once", "--timeout", "2s", "udp", addr)
		if exit != core.ExitNotReady {
			t.Fatalf("应答桩 invert 应 1，得到 %d out=%q err=%q", exit, out, errb)
		}
	})

	t.Run("closed does not spawn", func(t *testing.T) {
		out, _, exit := runCLI("--once", "--timeout", "2s", "udp", "127.0.0.1:1", "--", "hostname")
		if exit != core.ExitNotReady {
			t.Fatalf("exit=%d out=%q", exit, out)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("探测失败不应 spawn：%q", out)
		}
	})

	t.Run("invert closed then exec", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "--timeout", "2s", "udp", "127.0.0.1:1", "--", "hostname")
		if exit != 0 {
			t.Fatalf("exit=%d stderr=%q stdout=%q", exit, errb, out)
		}
		if strings.Contains(out, "ready") {
			t.Errorf("有 -- 时 stdout 不应含 ready：%q", out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})

	t.Run("host port then exec invert", func(t *testing.T) {
		out, errb, exit := runCLI("--invert", "--once", "--timeout", "2s", "udp", "127.0.0.1", "1", "--", "hostname")
		if exit != 0 {
			t.Fatalf("双参数 + -- 应 0，得到 %d err=%q out=%q", exit, errb, out)
		}
		if strings.TrimSpace(out) == "" {
			t.Errorf("hostname 应写 stdout：%q", out)
		}
	})
}
