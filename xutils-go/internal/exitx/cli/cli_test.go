package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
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
		"exitx 127",
		"exitx --json 0xC0000005",
		"exitx --domain posix 1",
		"LASTEXITCODE=1 exitx last",
		"exitx last",
		"exitx run -- cmd /c exit 1",
		"exitx --json run -- cmd /c exit 1",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少示例 %q", s)
		}
	}
	if !strings.Contains(out, "退出码") {
		t.Error("help 应含退出码表")
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "exitx 0.6.0" {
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
		{"extra args", []string{"127", "extra"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--nope", "127"}, core.ExitUsage, core.CodeUsageError},
		{"bad literal", []string{"not-a-code"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"bare hex", []string{"C0000005"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"unknown domain", []string{"--domain", "sqlite", "1"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"uppercase domain", []string{"--domain", "POSIX", "1"}, core.ExitInvalidInput, core.CodeInvalidInput},
		{"comma domain", []string{"--domain", "posix,win32", "1"}, core.ExitInvalidInput, core.CodeInvalidInput},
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

func TestQuietNamesOnly(t *testing.T) {
	out, errb, exit := runCLI("-q", "127")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "command_not_found" {
		t.Errorf("quiet stdout=%q", out)
	}
	if strings.Contains(errb, "exitx: input") {
		t.Errorf("quiet 不应有解析摘要：%q", errb)
	}
}

func TestJSONSuccess(t *testing.T) {
	out, _, exit := runCLI("--json", "0xC0000005")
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
	if env.Tool != "exitx" || env.Command != "exitx" || env.Version != "0.6.0" {
		t.Fatalf("header=%+v", env)
	}
	if env.Result.Value.Unsigned != 0xC0000005 {
		t.Fatalf("value=%+v", env.Result.Value)
	}
	found := false
	for _, m := range env.Result.Matches {
		if m.Domain == core.DomainNTStatus && m.Name == "STATUS_ACCESS_VIOLATION" {
			found = true
		}
	}
	if !found {
		t.Fatalf("matches=%+v", env.Result.Matches)
	}
}

func TestJSONUnknownStillOK(t *testing.T) {
	out, _, exit := runCLI("--json", "42")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d", exit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil || len(env.Result.Matches) != 0 {
		t.Fatalf("%+v", env)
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

func TestDashLiteralIsInvalidInput(t *testing.T) {
	_, _, exit := runCLI("-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d", exit)
	}
}

func TestSignedViaEndOfFlags(t *testing.T) {
	out, _, exit := runCLI("--json", "--", "-1073741819")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Value.Unsigned != 0xC0000005 {
		t.Fatalf("%+v", env.Result)
	}
}

func TestSignedWithoutEndOfFlags(t *testing.T) {
	out, _, exit := runCLI("--json", "-1073741819")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Value.Unsigned != 0xC0000005 {
		t.Fatalf("%+v", env.Result)
	}
}

func TestStderrNotResult(t *testing.T) {
	out, errb, exit := runCLI("127")
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("默认人类轨 stderr 应空：%q", errb)
	}
	if !strings.Contains(out, "command_not_found") {
		t.Errorf("stdout=%q", out)
	}
}

func TestDomainPosixFiltersWin32(t *testing.T) {
	out, _, exit := runCLI("--json", "--domain", "posix", "1")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || len(env.Result.Matches) != 1 || env.Result.Matches[0].Domain != core.DomainPOSIX {
		t.Fatalf("matches=%+v", env.Result)
	}
	if strings.Contains(out, "ERROR_INVALID_FUNCTION") {
		t.Fatalf("JSON 不应含 win32：%s", out)
	}
}

func TestDomainErrnoEmptyStillOK(t *testing.T) {
	out, _, exit := runCLI("--json", "--domain", "errno", "1")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil || len(env.Result.Matches) != 0 {
		t.Fatalf("%+v", env)
	}
}

func TestDomainRepeatable(t *testing.T) {
	out, _, exit := runCLI("--json", "--domain", "posix", "--domain", "win32", "1")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || len(env.Result.Matches) != 2 {
		t.Fatalf("matches=%+v", env.Result)
	}
	if env.Result.Matches[0].Domain != core.DomainPOSIX || env.Result.Matches[1].Domain != core.DomainWin32 {
		t.Fatalf("域序=%+v", env.Result.Matches)
	}
}

func TestDomainMissingValueIsUsage(t *testing.T) {
	out, _, exit := runCLI("--json", "--domain")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("%+v", env)
	}
}

func TestLastReadsEnv(t *testing.T) {
	t.Setenv(core.EnvLastExit, "1")
	out, _, exit := runCLI("--json", "last")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Command != core.CommandLast || env.Version != "0.6.0" || env.Error != nil || env.Result == nil {
		t.Fatalf("%+v", env)
	}
	if env.Result.Input != "1" || env.Result.Value.Unsigned != 1 {
		t.Fatalf("result=%+v", env.Result)
	}
	if len(env.Result.Matches) < 2 {
		t.Fatalf("应双域：%+v", env.Result.Matches)
	}
}

func TestLastUnsetIsNoLast(t *testing.T) {
	t.Setenv(core.EnvLastExit, "placeholder")
	if err := os.Unsetenv(core.EnvLastExit); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("--json", "last")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s err=%s", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandLast || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNoLast {
		t.Fatalf("%+v", env)
	}
}

func TestLastNonIntegerIsNoLast(t *testing.T) {
	t.Setenv(core.EnvLastExit, "0xC0000005")
	out, _, exit := runCLI("--json", "last")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeNoLast || env.Command != core.CommandLast {
		t.Fatalf("%+v", env)
	}
}

func TestLastDomainPosix(t *testing.T) {
	t.Setenv(core.EnvLastExit, "1")
	out, _, exit := runCLI("--json", "--domain", "posix", "last")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Command != core.CommandLast || env.Result == nil || len(env.Result.Matches) != 1 || env.Result.Matches[0].Domain != core.DomainPOSIX {
		t.Fatalf("%+v", env.Result)
	}
}

func TestLastExtraArgsIsUsage(t *testing.T) {
	t.Setenv(core.EnvLastExit, "1")
	out, _, exit := runCLI("--json", "last", "127")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandLast || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("%+v", env)
	}
}
