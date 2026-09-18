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

func decodeEnvelope(t *testing.T, out string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatalf("json: %v %s", err, out)
	}
	return env
}

func parseResult(t *testing.T, env output.Envelope) core.ParseReport {
	t.Helper()
	raw, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var r core.ParseReport
	if err := json.Unmarshal(raw, &r); err != nil {
		t.Fatal(err)
	}
	return r
}

func codecResult(t *testing.T, env output.Envelope) core.CodecReport {
	t.Helper()
	raw, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var r core.CodecReport
	if err := json.Unmarshal(raw, &r); err != nil {
		t.Fatal(err)
	}
	return r
}

func joinResult(t *testing.T, env output.Envelope) core.JoinReport {
	t.Helper()
	raw, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var r core.JoinReport
	if err := json.Unmarshal(raw, &r); err != nil {
		t.Fatal(err)
	}
	return r
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{
		`urlx "https://user@example.com:8443/api?a=1#result"`,
		`urlx --json "https://example.com/search?q=xutils"`,
		`urlx encode "中文 文件.txt"`,
		`urlx join "https://example.com/api/" "../users"`,
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "urlx 0.3.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestUsageErrors(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		errc string
		cmd  string
	}{
		{"missing args", []string{}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"extra args", []string{"https://example.com/", "extra"}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"unknown flag", []string{"--nope", "https://example.com/"}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"empty after trim", []string{"   "}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandName},
		{"malformed ipv6", []string{"http://["}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandName},
		{"whitespace host", []string{"http://ex ample.com"}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandName},
		{"encode missing", []string{"encode"}, core.ExitUsage, core.CodeUsageError, core.CommandEncode},
		{"decode extra", []string{"decode", "a", "b"}, core.ExitUsage, core.CodeUsageError, core.CommandDecode},
		{"join missing", []string{"join"}, core.ExitUsage, core.CodeUsageError, core.CommandJoin},
		{"join missing ref", []string{"join", "https://example.com/"}, core.ExitUsage, core.CodeUsageError, core.CommandJoin},
		{"join extra", []string{"join", "https://example.com/", "../users", "extra"}, core.ExitUsage, core.CodeUsageError, core.CommandJoin},
		{"join invalid", []string{"join", "http://[", "../users"}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandJoin},
		{"encode empty", []string{"encode", ""}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandEncode},
		{"decode bad percent", []string{"decode", "%ZZ"}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandDecode},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			args := append([]string{"--json"}, c.args...)
			out, _, exit := runCLI(args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.code, out)
			}
			env := decodeEnvelope(t, out)
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errc {
				t.Fatalf("envelope=%+v", env)
			}
			if env.Command != c.cmd {
				t.Fatalf("command=%q 期望 %q", env.Command, c.cmd)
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
	env := decodeEnvelope(t, out)
	if !env.OK || env.Error != nil || env.Result == nil {
		t.Fatalf("%+v", env)
	}
	if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.3.0" {
		t.Fatalf("header=%+v", env)
	}
	r := parseResult(t, env)
	if r.Host != "example.com" || r.Path != "/search" {
		t.Fatalf("result=%+v", r)
	}
	if len(r.Query) != 1 || r.Query[0].Key != "q" || r.Query[0].Value != "xutils" {
		t.Fatalf("query=%+v", r.Query)
	}
}

func TestEncodeJSONAndHuman(t *testing.T) {
	out, errb, exit := runCLI("encode", "中文 文件.txt")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	want := "%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt"
	if strings.TrimSpace(out) != want {
		t.Fatalf("human=%q", out)
	}

	jout, _, exit := runCLI("--json", "encode", "中文 文件.txt")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	env := decodeEnvelope(t, jout)
	if !env.OK || env.Command != core.CommandEncode || env.Version != "0.3.0" {
		t.Fatalf("header=%+v", env)
	}
	c := codecResult(t, env)
	if c.Input != "中文 文件.txt" || c.Output != want {
		t.Fatalf("codec=%+v", c)
	}
}

func TestDecodeJSON(t *testing.T) {
	out, _, exit := runCLI("--json", "decode", "%E4%B8%AD%E6%96%87")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandDecode {
		t.Fatalf("command=%q", env.Command)
	}
	c := codecResult(t, env)
	if c.Output != "中文" {
		t.Fatalf("codec=%+v", c)
	}
}

func TestEncodeFlagsAfterVerb(t *testing.T) {
	out, _, exit := runCLI("encode", "--json", "a b")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandEncode {
		t.Fatalf("command=%q", env.Command)
	}
	c := codecResult(t, env)
	if c.Output != "a%20b" {
		t.Fatalf("codec=%+v", c)
	}
}

func TestJoinJSONAndHuman(t *testing.T) {
	out, errb, exit := runCLI("join", "https://example.com/api/", "../users")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	want := "https://example.com/users"
	if strings.TrimSpace(out) != want {
		t.Fatalf("human=%q", out)
	}

	jout, _, exit := runCLI("--json", "join", "https://example.com/api/", "../users")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	env := decodeEnvelope(t, jout)
	if !env.OK || env.Command != core.CommandJoin || env.Version != "0.3.0" {
		t.Fatalf("header=%+v", env)
	}
	j := joinResult(t, env)
	if j.Base != "https://example.com/api/" || j.Ref != "../users" || j.Resolved != want {
		t.Fatalf("join=%+v", j)
	}
}

func TestJoinFlagsAfterVerb(t *testing.T) {
	out, _, exit := runCLI("join", "--json", "https://example.com/api/", "../users")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandJoin {
		t.Fatalf("command=%q", env.Command)
	}
	j := joinResult(t, env)
	if j.Resolved != "https://example.com/users" {
		t.Fatalf("join=%+v", j)
	}
}

func TestLiteralJoinIsVerbNotParse(t *testing.T) {
	out, _, exit := runCLI("--json", "join")
	if exit != core.ExitUsage {
		t.Fatalf("单独 join 应走动词用法错误，exit=%d out=%s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandJoin || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("envelope=%+v", env)
	}
}

func TestDotSlashJoinStillParses(t *testing.T) {
	out, errb, exit := runCLI("./join")
	if exit != core.ExitOK {
		t.Fatalf("./join 应走 parse。exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "path: ./join") && !strings.Contains(out, "path: join") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestCapitalJoinStillParses(t *testing.T) {
	out, errb, exit := runCLI("Join")
	if exit != core.ExitOK {
		t.Fatalf("大小写敏感：Join 应走 parse。exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "path: Join") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestParseStillWorksWhenFirstTokenNotVerb(t *testing.T) {
	out, _, exit := runCLI("https://example.com/encode")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	if !strings.Contains(out, "scheme: https") || !strings.Contains(out, "path: /encode") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestCapitalEncodeStillParses(t *testing.T) {
	out, errb, exit := runCLI("Encode")
	if exit != core.ExitOK {
		t.Fatalf("大小写敏感：Encode 应走 parse。exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "path: Encode") {
		t.Fatalf("stdout=%q", out)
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

func TestEncodeVerboseGoesToStderr(t *testing.T) {
	out, errb, exit := runCLI("-v", "encode", "ab")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "ab" {
		t.Errorf("stdout=%q", out)
	}
	if !strings.Contains(errb, "urlx: encode input_len=") {
		t.Errorf("stderr=%q", errb)
	}
}

func TestJoinVerboseGoesToStderr(t *testing.T) {
	out, errb, exit := runCLI("-v", "join", "https://example.com/api/", "../users")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "https://example.com/users" {
		t.Errorf("stdout=%q", out)
	}
	if !strings.Contains(errb, "urlx: join base=https://example.com/api/ ref=../users") {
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
