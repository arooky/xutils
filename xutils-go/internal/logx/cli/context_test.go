package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func TestContextArgvOrderExplicitZeroAndTracks(t *testing.T) {
	body := "" +
		"2026-01-01T00:00:00Z INFO before\n" +
		"2026-01-01T00:00:01Z ERROR hit\n" +
		"2026-01-01T00:00:02Z INFO after\n"
	p := writeLog(t, body)

	env := decodeEnvelope(t, mustRun(t, "-C", "2", "-A", "0", "-B", "1", "--contains", "hit", "--json", p))
	if env.Result.BeforeContext == nil || *env.Result.BeforeContext != 1 || env.Result.AfterContext == nil || *env.Result.AfterContext != 0 {
		t.Fatalf("argv 顺序：before=%v after=%v", env.Result.BeforeContext, env.Result.AfterContext)
	}
	if env.Result.Scanned != 3 || env.Result.Matched != 1 || len(env.Result.Events) != 2 {
		t.Fatalf("计数 scanned=%d matched=%d len=%d", env.Result.Scanned, env.Result.Matched, len(env.Result.Events))
	}
	if env.Result.Events[0].Role != core.RoleContext || env.Result.Events[1].Role != core.RoleMatch {
		t.Fatalf("角色：%s %s", env.Result.Events[0].Role, env.Result.Events[1].Role)
	}

	rawAfter := mustRun(t, "--after-context", "0", "--contains", "hit", "--json", p)
	onlyAfter := decodeEnvelope(t, rawAfter)
	if onlyAfter.Result.AfterContext == nil || *onlyAfter.Result.AfterContext != 0 {
		t.Fatalf("显式 0：%v", onlyAfter.Result.AfterContext)
	}
	if strings.Contains(rawAfter, `"before_context"`) {
		t.Fatalf("未指定 before 不得出现字段：%s", rawAfter)
	}
	if !strings.Contains(rawAfter, `"after_context"`) {
		t.Fatalf("显式 0 必须可区分：%s", rawAfter)
	}
	if len(onlyAfter.Result.Events) != 1 || onlyAfter.Result.Events[0].Role != core.RoleMatch || onlyAfter.Result.Matched != 1 {
		t.Fatalf("窗口 0 只有命中：%+v", onlyAfter.Result)
	}

	plus := decodeEnvelope(t, mustRun(t, "-A", "+2", "--contains", "hit", "--json", p))
	if plus.Result.AfterContext == nil || *plus.Result.AfterContext != 2 || plus.Result.BeforeContext != nil {
		t.Fatalf("+2：%v %v", plus.Result.BeforeContext, plus.Result.AfterContext)
	}

	human, _, exit := runCLI("-C", "1", "--contains", "hit", p)
	if exit != 0 || !strings.Contains(human, "context\t") || !strings.Contains(human, "match\t") || !strings.Contains(human, "\terror\thit") {
		t.Fatalf("人类轨 exit=%d %q", exit, human)
	}
	quiet, _, exit := runCLI("-q", "-C", "1", "--contains", "hit", p)
	if exit != 0 || quiet != "before\nhit\nafter\n" {
		t.Fatalf("quiet=%q exit=%d", quiet, exit)
	}
	_, verbose, exit := runCLI("-vv", "-C", "1", "--contains", "hit", p)
	if exit != 0 || !strings.Contains(verbose, "scanned=3") || !strings.Contains(verbose, "matched=1") || !strings.Contains(verbose, "before_context=1") || !strings.Contains(verbose, "after_context=1") {
		t.Fatalf("verbose=%q", verbose)
	}

	defRaw, defErr, exit := runCLI("--json", p)
	if exit != 0 {
		t.Fatal(defErr)
	}
	if strings.Contains(defRaw, `"role"`) || strings.Contains(defRaw, "before_context") || strings.Contains(defRaw, "after_context") {
		t.Fatalf("缺省 JSON 不得出现上下文字段：%s", defRaw)
	}
	def := decodeEnvelope(t, defRaw)
	if def.Version != "0.14.0" || def.Result.Matched != len(def.Result.Events) || def.Result.Matched != 3 {
		t.Fatalf("缺省集合：%+v", def.Result)
	}
	humanDef, _, exit := runCLI(p)
	if exit != 0 || strings.Contains(humanDef, "match\t") || strings.Contains(humanDef, "context\t") {
		t.Fatalf("缺省人类轨：%q", humanDef)
	}
	_, vv, exit := runCLI("-vv", p)
	if exit != 0 || strings.Contains(vv, "before_context=") || strings.Contains(vv, "after_context=") {
		t.Fatalf("缺省 -vv：%q", vv)
	}
}

func TestContextInvalidBeforeIOAndFollowAccepted(t *testing.T) {
	missing := "no-such-logx-context.log"
	cases := []struct {
		name string
		args []string
		code int
		snip string
	}{
		{"missing A", []string{"-A"}, core.ExitUsage, ""},
		{"missing B", []string{"--before-context"}, core.ExitUsage, ""},
		{"missing C", []string{"-C"}, core.ExitUsage, ""},
		{"empty equals", []string{"--context=", missing}, core.ExitInvalidInput, "不能为空"},
		{"empty arg", []string{"-A", "", missing}, core.ExitInvalidInput, "不能为空"},
		{"negative", []string{"-B", "-1", missing}, core.ExitInvalidInput, "非负整数"},
		{"neg zero", []string{"-A", "-0", missing}, core.ExitInvalidInput, "非负整数"},
		{"fraction", []string{"-C", "1.5", missing}, core.ExitInvalidInput, "非负整数"},
		{"word", []string{"--after-context", "foo", missing}, core.ExitInvalidInput, "非负整数"},
		{"hex", []string{"-B", "0x10", missing}, core.ExitInvalidInput, "非负整数"},
		{"space", []string{"-A", " 1", missing}, core.ExitInvalidInput, "非负整数"},
		{"overflow", []string{"-C", strings.Repeat("9", 40), missing}, core.ExitInvalidInput, "超出整数范围"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			out, errb, exit := runCLI(tc.args...)
			if exit != tc.code {
				t.Fatalf("exit=%d want %d err=%q out=%q", exit, tc.code, errb, out)
			}
			if tc.snip != "" && !strings.Contains(errb, tc.snip) {
				t.Fatalf("err=%q", errb)
			}
			if tc.code == core.ExitInvalidInput && (strings.Contains(errb, "路径不存在") || strings.Contains(out, missing)) {
				t.Fatalf("非法值不得先碰到路径错误：out=%q err=%q", out, errb)
			}
		})
	}

	out, errb, exit := runCLI("--json", "-A", "nope", missing)
	if exit != core.ExitInvalidInput {
		t.Fatalf("json exit=%d %s", exit, errb)
	}
	env := decodeEnvelope(t, out)
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput {
		t.Fatalf("%+v", env)
	}

	dir := t.TempDir()
	inside := filepath.Join(dir, "a.log")
	if err := os.WriteFile(inside, []byte("2026-01-01T00:00:00Z INFO secret-expand\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit = runCLI("-A", "-1", dir)
	if exit != core.ExitInvalidInput || strings.Contains(out, "secret-expand") || strings.Contains(errb, "secret-expand") {
		t.Fatalf("目录展开前应失败 exit=%d out=%q err=%q", exit, out, errb)
	}

	for _, args := range [][]string{
		{"-A", "-1", "-"},
		{"--context=", "-"},
		{"-B", "1.2", "-"},
	} {
		in := &countingReader{}
		var stdout, stderr bytes.Buffer
		exit := RunWith(args, &stdout, &stderr, in, false, time.Now(), core.FollowCtl{})
		if exit != core.ExitInvalidInput || in.reads != 0 {
			t.Fatalf("%v exit=%d reads=%d err=%q", args, exit, in.reads, stderr.String())
		}
	}

	// v0.10：上下文 flag 与 -f 同现不再是用法错误；合法取值走到路径检查（4），非法取值仍为 3 且先于路径。
	followOK := [][]string{
		{"-f", "-A", "1", missing},
		{"-f", "-B", "0", missing},
		{"-f", "-C", "0", missing},
		{"--follow", "--after-context", "1", missing},
		{"--json", "-f", "-A", "1", missing},
		{"-A", "0", "--follow", missing},
		{"--context", "0", "-f", missing},
		{"-B", "1", "--json", "-f", missing},
		{"-f", "--before-context=0", missing},
	}
	for _, args := range followOK {
		out, errb, exit := runCLI(args...)
		if exit != core.ExitNotFound || strings.Contains(errb, "同用") || strings.Contains(out, "usage_error") {
			t.Fatalf("%v exit=%d err=%q out=%q", args, exit, errb, out)
		}
	}
	followBad := []struct {
		args []string
		snip string
	}{
		{[]string{"-f", "-A", "-1", missing}, "非负整数"},
		{[]string{"-f", "-A", "1", "--level", "nope", missing}, "级别"},
		{[]string{"--json", "-f", "--context=", missing}, "不能为空"},
		{[]string{"-f", "-C", "1.5", "--idle-timeout", "10ms", missing}, "非负整数"},
	}
	for _, tc := range followBad {
		out, errb, exit := runCLI(tc.args...)
		if exit != core.ExitInvalidInput || strings.Contains(errb, "路径不存在") || strings.Contains(out, "路径不存在") {
			t.Fatalf("%v exit=%d err=%q out=%q", tc.args, exit, errb, out)
		}
		if !strings.Contains(errb+out, tc.snip) {
			t.Fatalf("%v err=%q out=%q", tc.args, errb, out)
		}
	}

	in := &countingReader{}
	var stdout, stderr bytes.Buffer
	exit = RunWith([]string{"-f", "-C", "-1", "-"}, &stdout, &stderr, in, false, time.Now(), core.FollowCtl{})
	if exit != core.ExitInvalidInput || in.reads != 0 {
		t.Fatalf("stdin follow exit=%d reads=%d err=%q", exit, in.reads, stderr.String())
	}
	stdout.Reset()
	exit = RunWith([]string{"--json", "-f", "-A", "x", "-"}, &stdout, &stderr, in, false, time.Now(), core.FollowCtl{})
	if exit != core.ExitInvalidInput || in.reads != 0 {
		t.Fatalf("json follow exit=%d reads=%d out=%q", exit, in.reads, stdout.String())
	}
	var envFollow output.Envelope
	if err := json.Unmarshal(stdout.Bytes(), &envFollow); err != nil {
		t.Fatal(err)
	}
	if envFollow.OK || envFollow.Error == nil || envFollow.Error.Code != core.CodeInvalidInput {
		t.Fatalf("%+v", envFollow)
	}

	// 级别错误仍先于上下文取值，且都先于路径。
	_, errb, exit = runCLI("--level", "nope", "-A", "-1", missing)
	if exit != core.ExitInvalidInput || !strings.Contains(errb, "级别") || strings.Contains(errb, "路径不存在") || strings.Contains(errb, "非负整数") {
		t.Fatalf("优先级 err=%q exit=%d", errb, exit)
	}
}

func TestContextDoesNotCrossFilesAndFollowWithoutContextUnchanged(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-01-01T00:00:01Z INFO before\n2026-01-01T00:00:03Z ERROR hit\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("2026-01-01T00:00:02Z INFO from-b\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	env := decodeEnvelope(t, mustRun(t, "-A", "1", "--contains", "hit", "--json", a, b))
	if env.Result.Matched != 1 || len(env.Result.Events) != 1 || env.Result.Events[0].Message != "hit" {
		t.Fatalf("不得把后一个文件当成 after：%+v", env.Result.Events)
	}
	if env.Result.Scanned != 3 {
		t.Fatalf("scanned=%d", env.Result.Scanned)
	}

	stdin := bytes.NewReader([]byte("2026-01-01T00:00:00Z INFO a\n2026-01-01T00:00:01Z ERROR hit\n2026-01-01T00:00:02Z INFO b\n"))
	out, errb, exit := runCLIStdin(stdin, "-B", "1", "-A", "0", "--contains", "hit", "--json", "-")
	if exit != 0 {
		t.Fatalf("stdin exit=%d err=%q", exit, errb)
	}
	env = decodeEnvelope(t, out)
	if env.Result.Matched != 1 || len(env.Result.Events) != 2 || env.Result.Events[0].Role != core.RoleContext || env.Result.Events[1].Role != core.RoleMatch {
		t.Fatalf("stdin 上下文：%+v", env.Result.Events)
	}

	now := time.Date(2026, 7, 27, 0, 0, 0, 0, time.UTC)
	p := writeLog(t, "2026-01-01T00:00:00Z INFO started\n")
	stream, errb, exit := runCLIWith(now, fakeFollowClock(now), nil, "--json", "-f", "--idle-timeout", "50ms", p)
	if exit != 0 {
		t.Fatalf("follow exit=%d err=%q", exit, errb)
	}
	if strings.Contains(stream, `"role"`) || strings.Contains(stream, "before_context") || strings.Contains(stream, "after_context") {
		t.Fatalf("follow JSONL 不得出现上下文字段：%s", stream)
	}
	if !strings.Contains(stream, `"version":"0.14.0"`) || !strings.Contains(stream, `"message":"started"`) {
		t.Fatalf("follow JSONL：%s", stream)
	}
}
