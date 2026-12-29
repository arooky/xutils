package cli

import (
	"bytes"
	"encoding/json"
	"io"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
	"github.com/xutils/xutils-go/internal/urlx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	return runCLIStdin(strings.NewReader(""), args...)
}

func runCLIStdin(stdin io.Reader, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	if stdin == nil {
		stdin = strings.NewReader("")
	}
	exit = Run(args, &out, &errb, stdin, false)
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

func decodeJSONL(t *testing.T, out string) []output.Envelope {
	t.Helper()
	raw := strings.TrimSpace(out)
	if raw == "" {
		return nil
	}
	lines := strings.Split(raw, "\n")
	envs := make([]output.Envelope, 0, len(lines))
	for i, line := range lines {
		line = strings.TrimSpace(line)
		if line == "" {
			continue
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(line), &env); err != nil {
			t.Fatalf("jsonl[%d]: %v %s", i, err, line)
		}
		envs = append(envs, env)
	}
	return envs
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

func setResult(t *testing.T, env output.Envelope) core.SetReport {
	t.Helper()
	raw, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var r core.SetReport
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
		`urlx set "https://example.com/search?q=old" "q=xutils"`,
		`urlx --json "https://例子.com/"`,
		`urlx --normalize -q "https://example.com:443/a"`,
		`urlx "https://xn--fsqu00a.com/"`,
		`printf 'https://example.com/\nhttps://example.org/\n' | urlx -`,
		`printf 'https://example.com/\nhttps://example.org/\n' | urlx --json -`,
		`urlx "https://example.com/search?q=old" --set q=xutils`,
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "urlx 0.12.0" {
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
		{"set missing", []string{"set"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"set missing pair", []string{"set", "https://example.com/"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"set no equals", []string{"set", "https://example.com/", "novalue"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"set empty key", []string{"set", "https://example.com/", "=1"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"set invalid", []string{"set", "http://[", "q=1"}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandSet},
		{"encode empty", []string{"encode", ""}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandEncode},
		{"decode bad percent", []string{"decode", "%ZZ"}, core.ExitInvalidInput, core.CodeInvalidInput, core.CommandDecode},
		{"stdin mixed extra", []string{"-", "https://example.com/"}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"stdin mixed before", []string{"https://example.com/", "-"}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"stdin mixed double", []string{"-", "-"}, core.ExitUsage, core.CodeUsageError, core.CommandName},
		{"encode with --set", []string{"encode", "--set", "a=1", "x"}, core.ExitUsage, core.CodeUsageError, core.CommandEncode},
		{"decode with --set", []string{"decode", "--set", "a=1", "x"}, core.ExitUsage, core.CodeUsageError, core.CommandDecode},
		{"join with --set", []string{"join", "--set", "a=1", "https://example.com/", "../x"}, core.ExitUsage, core.CodeUsageError, core.CommandJoin},
		{"verb set with --set", []string{"set", "--set", "a=1", "https://example.com/", "b=2"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"parse --set no equals", []string{"https://example.com/", "--set", "novalue"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"parse --set empty key", []string{"https://example.com/", "--set", "=1"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
		{"parse --set extra args", []string{"https://example.com/", "extra", "--set", "a=1"}, core.ExitUsage, core.CodeUsageError, core.CommandSet},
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
	if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.12.0" {
		t.Fatalf("header=%+v", env)
	}
	r := parseResult(t, env)
	if r.Host != "example.com" || r.Path != "/search" {
		t.Fatalf("result=%+v", r)
	}
	if r.HostUnicode == nil || *r.HostUnicode != "example.com" {
		t.Fatalf("host_unicode=%v", r.HostUnicode)
	}
	if !strings.Contains(out, `"host_unicode": "example.com"`) {
		t.Errorf("JSON 应始终输出 host_unicode：%s", out)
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
	if !env.OK || env.Command != core.CommandEncode || env.Version != "0.12.0" {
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
	if !env.OK || env.Command != core.CommandJoin || env.Version != "0.12.0" {
		t.Fatalf("header=%+v", env)
	}
	j := joinResult(t, env)
	if j.Base != "https://example.com/api/" || j.Ref != "../users" || j.Resolved != want {
		t.Fatalf("join=%+v", j)
	}
	if j.HostUnicode == nil || *j.HostUnicode != "example.com" {
		t.Fatalf("host_unicode=%v", j.HostUnicode)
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

func TestSetJSONAndHuman(t *testing.T) {
	out, errb, exit := runCLI("set", "https://example.com/search?q=old", "q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	want := "https://example.com/search?q=xutils"
	if strings.TrimSpace(out) != want {
		t.Fatalf("human=%q", out)
	}

	jout, _, exit := runCLI("--json", "set", "https://example.com/search?q=old", "q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	env := decodeEnvelope(t, jout)
	if !env.OK || env.Command != core.CommandSet || env.Version != "0.12.0" {
		t.Fatalf("header=%+v", env)
	}
	s := setResult(t, env)
	if s.Input != "https://example.com/search?q=old" || s.Href != want {
		t.Fatalf("set=%+v", s)
	}
	if len(s.Set) != 1 || s.Set[0].Key != "q" || s.Set[0].Value != "xutils" {
		t.Fatalf("set pairs=%+v", s.Set)
	}
	if s.HostUnicode == nil || *s.HostUnicode != "example.com" {
		t.Fatalf("host_unicode=%v", s.HostUnicode)
	}
}

func TestSetFlagsAfterVerb(t *testing.T) {
	out, _, exit := runCLI("set", "--json", "https://example.com/search?q=old", "q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandSet {
		t.Fatalf("command=%q", env.Command)
	}
	s := setResult(t, env)
	if s.Href != "https://example.com/search?q=xutils" {
		t.Fatalf("set=%+v", s)
	}
}

func TestLiteralSetIsVerbNotParse(t *testing.T) {
	out, _, exit := runCLI("--json", "set")
	if exit != core.ExitUsage {
		t.Fatalf("单独 set 应走动词用法错误，exit=%d out=%s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Command != core.CommandSet || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("envelope=%+v", env)
	}
}

func TestDotSlashSetStillParses(t *testing.T) {
	out, errb, exit := runCLI("./set")
	if exit != core.ExitOK {
		t.Fatalf("./set 应走 parse。exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "path: ./set") && !strings.Contains(out, "path: set") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestCapitalSetStillParses(t *testing.T) {
	out, errb, exit := runCLI("Set")
	if exit != core.ExitOK {
		t.Fatalf("大小写敏感：Set 应走 parse。exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "path: Set") {
		t.Fatalf("stdout=%q", out)
	}
}

func TestSetLastWriteWinsCLI(t *testing.T) {
	out, errb, exit := runCLI("set", "https://example.com/", "a=1", "a=2")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/?a=2" {
		t.Fatalf("后者覆盖 stdout=%q", out)
	}
}

func TestSetVerboseGoesToStderr(t *testing.T) {
	out, errb, exit := runCLI("-v", "set", "https://example.com/search?q=old", "q=xutils")
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "https://example.com/search?q=xutils" {
		t.Errorf("stdout=%q", out)
	}
	if !strings.Contains(errb, "urlx: set input=https://example.com/search?q=old keys=q") {
		t.Errorf("stderr=%q", errb)
	}
}

func TestNormalizeQuietStrips443(t *testing.T) {
	out, errb, exit := runCLI("--normalize", "-q", "https://example.com:443/a")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/a" {
		t.Fatalf("stdout=%q", out)
	}
}

func TestNormalizeJSONKeepsPortField(t *testing.T) {
	out, _, exit := runCLI("--normalize", "--json", "https://example.com:443/a")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d %s", exit, out)
	}
	env := decodeEnvelope(t, out)
	if env.Version != core.Version || !env.OK {
		t.Fatalf("header=%+v", env)
	}
	r := parseResult(t, env)
	if r.Normalized != "https://example.com/a" {
		t.Fatalf("normalized=%q", r.Normalized)
	}
	if r.Port != "443" || r.HostPort != "example.com:443" {
		t.Fatalf("分量应保留原文端口：%+v", r)
	}
}

func TestNormalizeJoinAndSet(t *testing.T) {
	out, errb, exit := runCLI("--normalize", "join", "https://example.com:443/api/", "../a")
	if exit != core.ExitOK {
		t.Fatalf("join exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/a" {
		t.Fatalf("join stdout=%q", out)
	}

	out, errb, exit = runCLI("set", "--normalize", "https://example.com:443/search?q=old", "q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("set exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/search?q=xutils" {
		t.Fatalf("set stdout=%q", out)
	}
}

func TestNormalizeIgnoredByEncode(t *testing.T) {
	out, errb, exit := runCLI("--normalize", "encode", "a b")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "a%20b" {
		t.Fatalf("encode 应忽略 --normalize：%q", out)
	}
}

func TestHostUnicodeJSONAndHuman(t *testing.T) {
	out, errb, exit := runCLI("https://例子.com/")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "host: xn--fsqu00a.com (例子.com)") {
		t.Fatalf("人类轨 Host 行应含汉字：%q", out)
	}

	jout, _, exit := runCLI("--json", "https://xn--fsqu00a.com/")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	env := decodeEnvelope(t, jout)
	r := parseResult(t, env)
	if r.Host != "xn--fsqu00a.com" || r.HostUnicode == nil || *r.HostUnicode != "例子.com" {
		t.Fatalf("result=%+v", r)
	}

	jout, _, exit = runCLI("--json", "join", "https://例子.com/api/", "../users")
	if exit != core.ExitOK {
		t.Fatalf("join json exit=%d %s", exit, jout)
	}
	j := joinResult(t, decodeEnvelope(t, jout))
	if j.Resolved != "https://xn--fsqu00a.com/users" || j.HostUnicode == nil || *j.HostUnicode != "例子.com" {
		t.Fatalf("join=%+v", j)
	}

	jout, _, exit = runCLI("--json", "set", "https://例子.com/search?q=old", "q=xutils")
	if exit != core.ExitOK {
		t.Fatalf("set json exit=%d %s", exit, jout)
	}
	s := setResult(t, decodeEnvelope(t, jout))
	if s.Href != "https://xn--fsqu00a.com/search?q=xutils" || s.HostUnicode == nil || *s.HostUnicode != "例子.com" {
		t.Fatalf("set=%+v", s)
	}
}

func TestHostUnicodeFailureIsNullExitOK(t *testing.T) {
	out, errb, exit := runCLI("--json", "https://xn--/")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	r := parseResult(t, decodeEnvelope(t, out))
	if r.Host != "xn--" || r.HostUnicode != nil {
		t.Fatalf("失败应为 null：%+v", r)
	}
	if !strings.Contains(out, `"host_unicode": null`) {
		t.Errorf("JSON 应为 null：%s", out)
	}
}

func TestParseSetFlagMatchesVerbHref(t *testing.T) {
	const raw = "https://example.com/search?q=old"
	flagOut, errb, flagExit := runCLI(raw, "--set", "q=xutils")
	if flagExit != core.ExitOK {
		t.Fatalf("flag exit=%d err=%q", flagExit, errb)
	}
	verbOut, errb, verbExit := runCLI("set", raw, "q=xutils")
	if verbExit != core.ExitOK {
		t.Fatalf("verb exit=%d err=%q", verbExit, errb)
	}
	if strings.TrimSpace(flagOut) != strings.TrimSpace(verbOut) {
		t.Fatalf("href 应相同：flag=%q verb=%q", flagOut, verbOut)
	}
	if strings.TrimSpace(flagOut) != "https://example.com/search?q=xutils" {
		t.Fatalf("stdout=%q", flagOut)
	}

	flagJSON, _, flagExit := runCLI("--json", raw, "--set", "a=1", "--set", "b=2")
	if flagExit != core.ExitOK {
		t.Fatalf("flag json exit=%d %s", flagExit, flagJSON)
	}
	verbJSON, _, verbExit := runCLI("--json", "set", raw, "a=1", "b=2")
	if verbExit != core.ExitOK {
		t.Fatalf("verb json exit=%d %s", verbExit, verbJSON)
	}
	flagEnv := decodeEnvelope(t, flagJSON)
	verbEnv := decodeEnvelope(t, verbJSON)
	if flagEnv.Command != core.CommandSet || verbEnv.Command != core.CommandSet {
		t.Fatalf("command flag=%q verb=%q", flagEnv.Command, verbEnv.Command)
	}
	if flagEnv.Version != core.Version {
		t.Fatalf("version=%q", flagEnv.Version)
	}
	fs := setResult(t, flagEnv)
	vs := setResult(t, verbEnv)
	if fs.Href != vs.Href {
		t.Fatalf("json href 应相同：flag=%q verb=%q", fs.Href, vs.Href)
	}
	if fs.Href != "https://example.com/search?q=old&a=1&b=2" {
		t.Fatalf("href=%q", fs.Href)
	}
	if len(fs.Set) != 2 || fs.Set[0].Key != "a" || fs.Set[1].Key != "b" {
		t.Fatalf("set pairs=%+v", fs.Set)
	}
}

func TestParseSetFlagLastWriteWins(t *testing.T) {
	out, errb, exit := runCLI("https://example.com/", "--set", "a=1", "--set", "a=2")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/?a=2" {
		t.Fatalf("后者覆盖 stdout=%q", out)
	}
}

func TestParseSetFlagPreservesQueryLikeVerb(t *testing.T) {
	const raw = "https://example.com/?q=a+b&flag&p=%2f"
	flagOut, errb, flagExit := runCLI(raw, "--set", "page=1")
	if flagExit != core.ExitOK {
		t.Fatalf("flag exit=%d err=%q", flagExit, errb)
	}
	verbOut, _, verbExit := runCLI("set", raw, "page=1")
	if verbExit != core.ExitOK || strings.TrimSpace(flagOut) != strings.TrimSpace(verbOut) {
		t.Fatalf("flag=%q verb=%q", flagOut, verbOut)
	}
	want := "https://example.com/?q=a+b&flag&p=%2f&page=1"
	if strings.TrimSpace(flagOut) != want {
		t.Fatalf("stdout=%q", flagOut)
	}
}

func TestParseSetFlagKeepsCommaInValue(t *testing.T) {
	out, errb, exit := runCLI("--json", "https://example.com/", "--set", "a=b,c")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	s := setResult(t, decodeEnvelope(t, out))
	if len(s.Set) != 1 || s.Set[0].Key != "a" || s.Set[0].Value != "b,c" {
		t.Fatalf("不应按逗号拆：%+v", s.Set)
	}
	if s.Href != "https://example.com/?a=b%2Cc" {
		t.Fatalf("href=%q", s.Href)
	}
}

func TestVerboseAndResultRedactPassword(t *testing.T) {
	out, errb, exit := runCLI("-v", "https://user:s3cret@example.com/x")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(out, "password: ***") || strings.Contains(out, "s3cret") {
		t.Fatalf("分解结果应遮蔽密码：%q", out)
	}
	if strings.Contains(errb, "s3cret") || !strings.Contains(errb, "user:***@example.com/x") {
		t.Fatalf("stderr=%q", errb)
	}

	jout, _, exit := runCLI("--json", "https://user:s3cret@example.com/")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	r := parseResult(t, decodeEnvelope(t, jout))
	if r.Password != "***" || r.User != "user" || strings.Contains(jout, "s3cret") {
		t.Fatalf("JSON 结果应遮蔽密码：%+v", r)
	}

	bad, _, exit := runCLI("--json", "https://user:s3cret@ex ample.com")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d %s", exit, bad)
	}
	env := decodeEnvelope(t, bad)
	if env.Error == nil || strings.Contains(env.Error.Message, "s3cret") {
		t.Fatalf("诊断泄漏：%+v", env.Error)
	}
}

func TestReproducedDiagnosticsOmitSampleSecret(t *testing.T) {
	const secret = "sample-secret"

	out, errb, exit := runCLI("-v", "//u:"+secret+"@h/?x=https://x")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
	}
	if strings.Contains(errb, secret) {
		t.Fatalf("stderr 泄漏：%q", errb)
	}
	if !strings.Contains(errb, "input=//u:***@h/?x=https://x") {
		t.Fatalf("摘要=%q", errb)
	}
	if !strings.Contains(out, "password: ***") || strings.Contains(out, secret) {
		t.Fatalf("成功结果应遮蔽密码：%q", out)
	}

	jout, errb, exit := runCLI("--json", "//u:"+secret+"@h/?x=https://x")
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d %s", exit, jout)
	}
	r := parseResult(t, decodeEnvelope(t, jout))
	if r.Password != "***" || strings.Contains(jout, secret) {
		t.Fatalf("JSON 结果应遮蔽密码：%+v", r)
	}

	jout, errb, exit = runCLI("--json", "https://u:"+secret+" value@h/")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d out=%s err=%q", exit, jout, errb)
	}
	if strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("畸形 URL 泄漏 stderr=%q stdout=%q", errb, jout)
	}
	env := decodeEnvelope(t, jout)
	if env.Error == nil || strings.Contains(env.Error.Message, secret) {
		t.Fatalf("error.message=%+v", env.Error)
	}
	if !strings.Contains(env.Error.Message, "未编码空白") {
		t.Fatalf("message=%q", env.Error.Message)
	}

	jout, errb, exit = runCLI("--json", "set", "https://h/", "https://u:"+secret+"@h/")
	if exit != core.ExitUsage {
		t.Fatalf("set exit=%d out=%s err=%q", exit, jout, errb)
	}
	if strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("非法赋值泄漏 stderr=%q stdout=%q", errb, jout)
	}
	env = decodeEnvelope(t, jout)
	if env.Error == nil || strings.Contains(env.Error.Message, secret) || !strings.Contains(env.Error.Message, "<key>=<value>") {
		t.Fatalf("error.message=%+v", env.Error)
	}

	jout, errb, exit = runCLI("--json", "https://h/", "--set", "https://u:"+secret+"@h/")
	if exit != core.ExitUsage || strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("--set 泄漏 exit=%d stderr=%q stdout=%q", exit, errb, jout)
	}

	jout, errb, exit = runCLI("--json", "https://example.com/", "https://u:"+secret+"@h/")
	if exit != core.ExitUsage || strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("多余参数泄漏 exit=%d stderr=%q stdout=%q", exit, errb, jout)
	}

	jout, errb, exit = runCLI("--json", "join", "https://u:"+secret+" value@h/", "../x")
	if exit != core.ExitInvalidInput || strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("join 泄漏 exit=%d stderr=%q stdout=%q", exit, errb, jout)
	}

	jout, errb, exit = runCLI("--json", "decode", "https://u:"+secret+"@h/%ZZ")
	if exit != core.ExitInvalidInput || strings.Contains(errb, secret) || strings.Contains(jout, secret) {
		t.Fatalf("decode 泄漏 exit=%d stderr=%q stdout=%q", exit, errb, jout)
	}

	in := "https://u:" + secret + "@example.com/\nhttps://u:" + secret + " value@h/\n"
	jout, errb, exit = runCLIStdin(strings.NewReader(in), "--json", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("stdin exit=%d err=%q out=%s", exit, errb, jout)
	}
	if strings.Contains(errb, secret) {
		t.Fatalf("stdin stderr 泄漏：%q", errb)
	}
	envs := decodeJSONL(t, jout)
	if len(envs) != 2 || !envs[0].OK || envs[1].OK || envs[1].Error == nil {
		t.Fatalf("jsonl=%+v %+v", envs, jout)
	}
	if parseResult(t, envs[0]).Password != "***" || strings.Contains(jout, secret) {
		t.Fatalf("成功行应遮蔽密码：%s", jout)
	}
	if strings.Contains(envs[1].Error.Message, secret) {
		t.Fatalf("失败行 error.message 泄漏：%q", envs[1].Error.Message)
	}
}

func TestMultiURLDiagnosticsOmitEverySecret(t *testing.T) {
	const first = "first-secret"
	const second = "second-secret"
	const third = "third-secret"

	out, errb, exit := runCLI("-v", "join", "https://u:"+first+"@h", "https://v:"+second+"@other")
	if exit != core.ExitOK {
		t.Fatalf("join exit=%d err=%q out=%q", exit, errb, out)
	}
	if strings.Contains(errb, first) || strings.Contains(errb, second) {
		t.Fatalf("join stderr 泄漏：%q", errb)
	}
	if !strings.Contains(errb, "join base=https://u:***@h") || !strings.Contains(errb, "ref=https://v:***@other") {
		t.Fatalf("join 摘要=%q", errb)
	}
	if !strings.Contains(out, second) {
		t.Fatalf("成功 resolved 应保留 ref 原文：%q", out)
	}

	out, errb, exit = runCLI("-v", "join", "//u:"+first+"@h", "//v:"+second+"@other")
	if exit != core.ExitOK {
		t.Fatalf("协议相对 join exit=%d err=%q out=%q", exit, errb, out)
	}
	if strings.Contains(errb, first) || strings.Contains(errb, second) {
		t.Fatalf("协议相对 stderr 泄漏：%q", errb)
	}
	if !strings.Contains(errb, "base=//u:***@h") || !strings.Contains(errb, "ref=//v:***@other") {
		t.Fatalf("协议相对摘要=%q", errb)
	}
	if !strings.Contains(out, second) {
		t.Fatalf("协议相对成功结果应保留密码：%q", out)
	}

	jout, errb, exit := runCLI("--json", "https://example.com/", "https://u:"+first+"@h", "https://v:"+second+"@other")
	if exit != core.ExitUsage {
		t.Fatalf("多余参数 exit=%d out=%s err=%q", exit, jout, errb)
	}
	if strings.Contains(errb, first) || strings.Contains(errb, second) {
		t.Fatalf("多余参数 stderr 泄漏：%q", errb)
	}
	env := decodeEnvelope(t, jout)
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("envelope=%+v", env)
	}
	if strings.Contains(env.Error.Message, first) || strings.Contains(env.Error.Message, second) {
		t.Fatalf("error.message 泄漏：%q", env.Error.Message)
	}
	if !strings.Contains(env.Error.Message, "多余参数") ||
		!strings.Contains(env.Error.Message, "https://u:***@h") ||
		!strings.Contains(env.Error.Message, "https://v:***@other") {
		t.Fatalf("error.message=%q", env.Error.Message)
	}

	jout, errb, exit = runCLI("--json", "https://example.com/", "//u:"+first+"@h", "//v:"+second+"@other", "https://w:"+third+"@z")
	if exit != core.ExitUsage {
		t.Fatalf("三条多余参数 exit=%d out=%s err=%q", exit, jout, errb)
	}
	if strings.Contains(errb, first) || strings.Contains(errb, second) || strings.Contains(errb, third) {
		t.Fatalf("三条 stderr 泄漏：%q", errb)
	}
	env = decodeEnvelope(t, jout)
	if env.Error == nil ||
		strings.Contains(env.Error.Message, first) ||
		strings.Contains(env.Error.Message, second) ||
		strings.Contains(env.Error.Message, third) {
		t.Fatalf("三条 error.message=%+v", env.Error)
	}
	if !strings.Contains(env.Error.Message, "//u:***@h") ||
		!strings.Contains(env.Error.Message, "//v:***@other") ||
		!strings.Contains(env.Error.Message, "https://w:***@z") {
		t.Fatalf("三条 error.message=%q", env.Error.Message)
	}
}

func TestParseSetWithoutFlagStillParses(t *testing.T) {
	out, errb, exit := runCLI("https://example.com/search?q=old")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "scheme: https") || !strings.Contains(out, "  q = old") {
		t.Fatalf("缺省不加 --set 应仍是分量块：%q", out)
	}
}
