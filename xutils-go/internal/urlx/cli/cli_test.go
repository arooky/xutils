package cli

import (
	"bytes"
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
	"github.com/xutils/xutils-go/internal/urlx/output"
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
	for _, s := range []string{
		`urlx "https://user@example.com:8443/api?a=1#result"`,
		`urlx --json "https://example.com/search?q=xutils"`,
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "urlx 0.1.0" {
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
		{"extra args", []string{"https://example.com/", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "https://example.com/"}, core.ExitUsage, core.CodeUsageError},
		{"empty after trim", []string{"   "}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"malformed ipv6", []string{"http://["}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"whitespace host", []string{"http://ex ample.com"}, core.ExitInvalidInput, core.CodeInvalidInput},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			args := append([]string{"--json"}, c.args...)
			out, _, exit := runCLI(args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.code, out)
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

func TestQuietNormalizedOnly(t *testing.T) {
	out, errb, exit := runCLI("-q", "https://example.com/search?q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/search?q=xutils" {
		t.Errorf("quiet stdout=%q", out)
	}
	if strings.Contains(errb, "urlx: input") {
		t.Errorf("quiet 不应有解析摘要：%q", errb)
	}
	if strings.Contains(out, "scheme:") {
		t.Errorf("quiet 不应分量块：%q", out)
	}
}

func TestJSONSuccess(t *testing.T) {
	out, _, exit := runCLI("--json", "https://example.com/search?q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil {
		t.Fatalf("%+v", env)
	}
	if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.1.0" {
		t.Fatalf("header=%+v", env)
	}
	if env.Result.Host != "example.com" || env.Result.Path != "/search" {
		t.Fatalf("result=%+v", env.Result)
	}
	if len(env.Result.Query) != 1 || env.Result.Query[0].Key != "q" || env.Result.Query[0].Value != "xutils" {
		t.Fatalf("query=%+v", env.Result.Query)
	}
}

func TestNoColorEnvDisablesColor(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	if colorFrom(false, true) {
		t.Fatal("NO_COLOR 应禁用颜色")
	}
	if colorFrom(true, true) {
		t.Fatal("--no-color 应禁用颜色")
	}
}

func TestStderrNotResult(t *testing.T) {
	out, errb, exit := runCLI("https://example.com/")
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("默认人类轨 stderr 应空：%q", errb)
	}
	if !strings.Contains(out, "scheme: https") {
		t.Errorf("stdout=%q", out)
	}
}

func TestVerboseGoesToStderr(t *testing.T) {
	out, errb, exit := runCLI("-v", "https://example.com/x")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(out, "scheme: https") {
		t.Errorf("stdout=%q", out)
	}
	if !strings.Contains(errb, "urlx: input=https://example.com/x") {
		t.Errorf("stderr=%q", errb)
	}
}

func TestJSONImpliesQuiet(t *testing.T) {
	out, errb, exit := runCLI("--json", "-v", "https://example.com/")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("--json 隐含 quiet，stderr 应空：%q", errb)
	}
	if !strings.Contains(out, `"ok": true`) {
		t.Errorf("stdout=%q", out)
	}
}
