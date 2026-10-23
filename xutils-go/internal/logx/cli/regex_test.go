package cli

import (
	"bytes"
	"encoding/json"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

type countingReader struct{ reads int }

func (r *countingReader) Read(p []byte) (int, error) {
	r.reads++
	return 0, bytes.ErrTooLarge
}

func decodeEnvelope(t *testing.T, out string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatalf("%v\n%s", err, out)
	}
	return env
}

const regexBody = "" +
	"2026-01-02T00:00:00Z INFO connection refused\n" +
	"2026-01-02T00:00:01Z ERROR connection reset\n" +
	"2026-01-02T00:00:02Z ERROR Connection Refused\n" +
	"2026-01-02T00:00:03Z WARN 完成 42\n" +
	"2026-01-02T00:00:04Z ERROR retry connection refused\n" +
	"    at Worker.Run line 42\n"

func TestRegexLastWinsNoTrimFlagsAndUnicode(t *testing.T) {
	p := writeLog(t, regexBody)

	out, errb, exit := runCLI("--regex", "nope", "--regex", "^connection (refused|reset)$", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	env := decodeEnvelope(t, out)
	if env.Result == nil || env.Result.Scanned != 6 || env.Result.Matched != 2 {
		t.Fatalf("重复参数应最后一个生效：%+v", env.Result)
	}
	if env.Result.Regex == nil || *env.Result.Regex != "^connection (refused|reset)$" {
		t.Fatalf("regex=%v", env.Result.Regex)
	}
	if !strings.Contains(out, `"regex": "^connection (refused|reset)$"`) || strings.Contains(out, `"contains":`) {
		t.Fatalf("JSON 应只出现 regex：%s", out)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", "(?i)^connection refused$", "--json", p))
	if env.Result.Matched != 2 || env.Result.Events[1].Message != "Connection Refused" {
		t.Fatalf("(?i) 内联标志：%+v", env.Result.Events)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", "^Connection", "--json", p))
	if env.Result.Matched != 1 {
		t.Fatalf("默认区分大小写：%+v", env.Result.Events)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", `^\p{Han}+ \d+$`, "--json", p))
	if env.Result.Matched != 1 || env.Result.Events[0].Message != "完成 42" {
		t.Fatalf("Unicode：%+v", env.Result.Events)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", " refused", "--json", p))
	if env.Result.Matched != 2 || *env.Result.Regex != " refused" {
		t.Fatalf("前导空白不得 Trim：%+v", env.Result)
	}
	env = decodeEnvelope(t, mustRun(t, "--regex", "refused ", "--json", p))
	if env.Result.Matched != 0 || *env.Result.Regex != "refused " {
		t.Fatalf("尾部空白不得 Trim：%+v", env.Result)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", "ERROR|WARN|2026", "--json", p))
	if env.Result.Matched != 0 {
		t.Fatalf("不得匹配 Raw 中的级别或时间戳：%+v", env.Result.Events)
	}

	env = decodeEnvelope(t, mustRun(t, "--regex", `^\s+at Worker`, "--json", p))
	if env.Result.Matched != 1 || env.Result.Events[0].Level != "error" || env.Result.Events[0].Timestamp == nil {
		t.Fatalf("续行继承后再匹配：%+v", env.Result.Events)
	}
}

func mustRun(t *testing.T, args ...string) string {
	t.Helper()
	out, errb, exit := runCLI(args...)
	if exit != 0 {
		t.Fatalf("%v exit=%d err=%q out=%s", args, exit, errb, out)
	}
	return out
}

func TestRegexInvalidAndPriority(t *testing.T) {
	p := writeLog(t, regexBody)
	cases := []struct {
		name    string
		args    []string
		code    int
		errCode string
		msgHas  string
	}{
		{"missing value", []string{"--json", "--regex"}, core.ExitUsage, core.CodeUsageError, ""},
		{"empty equals", []string{"--json", "--regex=", p}, core.ExitInvalidInput, core.CodeInvalidInput, "--regex"},
		{"invalid", []string{"--json", "--regex", "(", p}, core.ExitInvalidInput, core.CodeInvalidInput, "--regex"},
		{"backref unsupported", []string{"--json", "--regex", `(a)\1`, p}, core.ExitInvalidInput, core.CodeInvalidInput, "--regex"},
		{"last empty wins", []string{"--json", "--regex", "ok", "--regex", "", p}, core.ExitInvalidInput, core.CodeInvalidInput, "--regex"},
		{"last valid wins", []string{"--json", "--regex", "(", "--regex", "ok", p}, core.ExitOK, "", ""},
		{"bad regex before missing path", []string{"--json", "--regex", "(", "no-such-logx-missing.log"}, core.ExitInvalidInput, core.CodeInvalidInput, "--regex"},
		{"bad level first", []string{"--json", "--level", "nope", "--regex", "(", p}, core.ExitInvalidInput, core.CodeInvalidInput, "无法识别的级别"},
		{"bad since first", []string{"--json", "--since", "zzz", "--regex", "(", p}, core.ExitInvalidInput, core.CodeInvalidInput, "zzz"},
		{"bad exclude first", []string{"--json", "--exclude", "[", "--regex", "(", p}, core.ExitInvalidInput, core.CodeInvalidInput, "--exclude"},
		{"empty contains first", []string{"--json", "--contains", "", "--regex", "(", p}, core.ExitInvalidInput, core.CodeInvalidInput, "--contains"},
		{"follow-only usage first", []string{"--json", "--idle-timeout", "1s", "--regex", "(", p}, core.ExitUsage, core.CodeUsageError, ""},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			out, errb, exit := runCLI(c.args...)
			if exit != c.code {
				t.Fatalf("exit=%d want=%d out=%s err=%s", exit, c.code, out, errb)
			}
			if c.code == core.ExitOK {
				return
			}
			env := decodeEnvelope(t, out)
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errCode {
				t.Fatalf("%+v", env)
			}
			if c.msgHas != "" && !strings.Contains(env.Error.Message, c.msgHas) {
				t.Fatalf("错误信息应指向 %s：%q", c.msgHas, env.Error.Message)
			}
		})
	}
}

func TestRegexInvalidFailsBeforeReadingStdin(t *testing.T) {
	for _, args := range [][]string{
		{"--regex", "(", "-"},
		{"--regex=", "-"},
		{"-f", "--regex", "(", "-"},
	} {
		in := &countingReader{}
		var out, errb bytes.Buffer
		exit := RunWith(args, &out, &errb, in, false, time.Now(), core.FollowCtl{})
		if exit != core.ExitInvalidInput {
			t.Fatalf("%v exit=%d err=%q", args, exit, errb.String())
		}
		if in.reads != 0 {
			t.Fatalf("%v 校验失败前不得读取 stdin，读了 %d 次", args, in.reads)
		}
		if !strings.Contains(errb.String(), "--regex") || out.Len() != 0 {
			t.Fatalf("%v 人类轨错误应写 stderr：out=%q err=%q", args, out.String(), errb.String())
		}
	}
}

func TestRegexAndContainsLevelZeroStdinTracks(t *testing.T) {
	p := writeLog(t, regexBody)

	env := decodeEnvelope(t, mustRun(t, "--level", "error", "--contains", "refused", "--regex", "^(retry )?connection", "--json", p))
	if env.Result.Matched != 1 || env.Result.Events[0].Message != "retry connection refused" {
		t.Fatalf("level/contains/regex 取 AND：%+v", env.Result.Events)
	}
	if env.Result.Contains == nil || *env.Result.Contains != "refused" || env.Result.Regex == nil || *env.Result.Regex != "^(retry )?connection" {
		t.Fatalf("%+v", env.Result)
	}

	out := mustRun(t, "--regex", "^nomatch$", "--json", p)
	env = decodeEnvelope(t, out)
	if env.Result.Matched != 0 || len(env.Result.Events) != 0 || env.Result.Scanned != 6 {
		t.Fatalf("0 命中应成功：%+v", env.Result)
	}
	if !strings.Contains(out, `"regex": "^nomatch$"`) || !strings.Contains(out, `"events": []`) {
		t.Fatalf("0 命中仍应写出 regex：%s", out)
	}

	out = mustRun(t, "--json", p)
	if strings.Contains(out, `"regex"`) {
		t.Fatalf("未传 --regex 不得出现字段：%s", out)
	}

	stdin := bytes.NewReader([]byte("2026-01-02T00:00:00Z INFO err-1\n2026-01-02T00:00:01Z INFO ok\n"))
	out, errb, exit := runCLIStdin(stdin, "--regex", `^err-\d$`, "--json", "-")
	if exit != 0 {
		t.Fatalf("stdin exit=%d err=%q", exit, errb)
	}
	env = decodeEnvelope(t, out)
	if env.Result.Path != "-" || env.Result.Matched != 1 || env.Result.Events[0].Message != "err-1" {
		t.Fatalf("stdin：%+v", env.Result)
	}

	human, errb, exit := runCLI("--regex", "^connection (refused|reset)$", p)
	if exit != 0 || errb != "" {
		t.Fatalf("人类轨 exit=%d err=%q", exit, errb)
	}
	lines := strings.Split(strings.TrimRight(human, "\n"), "\n")
	if len(lines) != 2 || !strings.HasSuffix(lines[0], "\tinfo\tconnection refused") || !strings.HasSuffix(lines[1], "\terror\tconnection reset") {
		t.Fatalf("人类轨：%q", human)
	}

	quiet, _, exit := runCLI("-q", "-vv", "--regex", "^connection (refused|reset)$", p)
	if exit != 0 || quiet != "connection refused\nconnection reset\n" {
		t.Fatalf("quiet：exit=%d %q", exit, quiet)
	}

	_, errb, exit = runCLI("-vv", "--contains", "conn", "--regex", "^connection", p)
	if exit != 0 || !strings.Contains(errb, "contains=conn regex=^connection") {
		t.Fatalf("-vv 应回显 regex：%q", errb)
	}
	_, errb, _ = runCLI("-vv", p)
	if strings.Contains(errb, "regex=") {
		t.Fatalf("未传 --regex 时 -vv 不回显：%q", errb)
	}
}

func TestRegexFollowJSONLEveryLineCarriesPattern(t *testing.T) {
	p := writeLog(t, regexBody)
	now := time.Date(2026, 10, 23, 12, 0, 0, 0, time.UTC)
	out, errb, exit := runCLIWith(now, fakeFollowClock(now), nil, "--json", "-f", "--idle-timeout", "50ms", "--regex", "connection (refused|reset)$", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 3 {
		t.Fatalf("三条命中各一行，不得另写汇总：%d\n%s", len(envs), out)
	}
	want := []string{"connection refused", "connection reset", "retry connection refused"}
	for i, env := range envs {
		if !env.OK || env.Result == nil || env.Result.Regex == nil || *env.Result.Regex != "connection (refused|reset)$" {
			t.Fatalf("第%d行应带 regex：%+v", i+1, env.Result)
		}
		if env.Result.Matched != i+1 || len(env.Result.Events) != 1 || env.Result.Events[0].Message != want[i] {
			t.Fatalf("第%d行：%+v", i+1, env.Result)
		}
	}

	in := bytes.NewReader([]byte("2026-01-02T00:00:00Z INFO conn-1\n2026-01-02T00:00:01Z INFO x\n"))
	out, errb, exit = runCLIWith(now, fakeFollowClock(now), in, "--json", "-f", "--regex", `^conn-\d$`, "-")
	if exit != 0 {
		t.Fatalf("stdin follow exit=%d err=%q", exit, errb)
	}
	envs = decodeJSONL(t, out)
	if len(envs) != 1 || envs[0].Result.Regex == nil || envs[0].Result.Events[0].Message != "conn-1" {
		t.Fatalf("stdin follow：%s", out)
	}

	human, _, exit := runCLIWith(now, fakeFollowClock(now), nil, "-f", "--idle-timeout", "50ms", "--regex", "^connection reset$", p)
	if exit != 0 || !strings.HasSuffix(strings.TrimRight(human, "\n"), "\terror\tconnection reset") || strings.Count(human, "\n") != 1 {
		t.Fatalf("follow 人类轨：%q", human)
	}
}
