package cli

import (
	"bytes"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
)

func TestCLIStaticKeepsContinuationTrailingSpace(t *testing.T) {
	if !strings.HasSuffix(contTrail, " ") {
		t.Fatal("夹具必须带尾部空格")
	}
	cases := []struct {
		name string
		body string
	}{
		{"lf", "2026-10-24T00:00:00Z INFO parent\n" + contTrail + "\n"},
		{"crlf", "2026-10-24T00:00:00Z INFO parent\r\n" + contTrail + "\r\n"},
		{"no-nl", "2026-10-24T00:00:00Z INFO parent\n" + contTrail},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			p := writeLog(t, c.body)
			out, errb, exit := runCLI("--json", p)
			if exit != 0 {
				t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
			}
			env := decodeEnvelope(t, out)
			if env.Version != core.Version || env.Result == nil || env.Result.Matched != 2 || len(env.Result.Events) != 2 {
				t.Fatalf("%+v", env.Result)
			}
			if env.Result.Events[0].Message != "parent" {
				t.Fatalf("普通行仍修剪：%q", env.Result.Events[0].Message)
			}
			child := env.Result.Events[1]
			if child.Message != contTrail || child.Raw != contTrail {
				t.Fatalf("静态 JSON message=%q raw=%q", child.Message, child.Raw)
			}

			filtered := decodeEnvelope(t, mustRun(t, "--json", "--regex", " $", p))
			if filtered.Result.Matched != 1 || len(filtered.Result.Events) != 1 || filtered.Result.Events[0].Message != contTrail {
				t.Fatalf(`regex " $" 应命中 1 条：%+v`, filtered.Result)
			}
			contained := decodeEnvelope(t, mustRun(t, "--json", "--contains", "child ", p))
			if contained.Result.Matched != 1 || contained.Result.Events[0].Message != contTrail {
				t.Fatalf("contains 尾空格：%+v", contained.Result)
			}

			quiet, _, exit := runCLI("-q", p)
			if exit != 0 || quiet != "parent\n"+contTrail+"\n" {
				t.Fatalf("quiet 应保留尾空格：%q", quiet)
			}
		})
	}
}

func TestCLIFollowJSONLKeepsContinuationTrailingSpace(t *testing.T) {
	body := "2026-10-24T00:00:00Z INFO parent\n" + contTrail
	p := writeLog(t, body)
	now := time.Date(2026, 10, 24, 0, 0, 0, 0, time.UTC)
	ctl := fakeFollowClock(now)

	out, errb, exit := runCLIWith(now, ctl, nil, "--json", "-f", "--idle-timeout", "50ms", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("JSONL 两行：%d\n%s", len(envs), out)
	}
	if envs[0].Version != core.Version || envs[1].Version != core.Version {
		t.Fatalf("version %s %s", envs[0].Version, envs[1].Version)
	}
	if envs[0].Result == nil || envs[0].Result.Events[0].Message != "parent" || envs[0].Result.Matched != 1 {
		t.Fatalf("首行：%+v", envs[0].Result)
	}
	child := envs[1].Result.Events[0]
	if envs[1].Result.Matched != 2 || child.Message != contTrail || child.Raw != contTrail {
		t.Fatalf("follow JSONL 应保留尾空格：%+v", envs[1].Result)
	}

	out, errb, exit = runCLIWith(now, ctl, bytes.NewReader(nil), "--json", "-f", "--idle-timeout", "50ms", "--regex", " $", p)
	if exit != 0 {
		t.Fatalf("regex exit=%d err=%q out=%s", exit, errb, out)
	}
	envs = decodeJSONL(t, out)
	if len(envs) != 1 || envs[0].Result == nil || envs[0].Result.Matched != 1 || envs[0].Result.Events[0].Message != contTrail {
		t.Fatalf(`follow JSONL regex " $" 应命中 1 条：%s`, out)
	}
	if envs[0].Result.Regex == nil || *envs[0].Result.Regex != " $" {
		t.Fatalf("regex 字段：%v", envs[0].Result.Regex)
	}
}

const contTrail = "    child "
