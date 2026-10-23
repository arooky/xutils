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

func writeLog(t *testing.T, body string) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestContainsLastWinsNoTrimAndLiteral(t *testing.T) {
	p := writeLog(t, ""+
		"2026-01-02T00:00:00Z INFO Error\n"+
		"2026-01-02T00:00:01Z INFO error\n"+
		"2026-01-02T00:00:02Z INFO a.b\n"+
		"2026-01-02T00:00:03Z INFO axb\n"+
		"2026-01-02T00:00:04Z INFO 完成\n"+
		"2026-01-02T00:00:05Z INFO hello world\n"+
		"2026-01-02T00:00:06Z INFO started\n")

	out, errb, exit := runCLI("--contains", "nope", "--contains", "Error", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Events[0].Message != "Error" {
		t.Fatalf("重复参数应最后一个生效：%+v", env.Result)
	}
	if env.Result.Contains == nil || *env.Result.Contains != "Error" {
		t.Fatalf("contains=%v", env.Result.Contains)
	}
	if !strings.Contains(out, `"contains": "Error"`) {
		t.Fatalf("JSON 应出现 contains：%s", out)
	}

	out, _, exit = runCLI("--contains", " started", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 0 || env.Result.Contains == nil || *env.Result.Contains != " started" {
		t.Fatalf("前导空白不得 Trim：%+v", env.Result)
	}

	out, _, exit = runCLI("--contains", "error ", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 0 || *env.Result.Contains != "error " {
		t.Fatalf("尾部空白不得 Trim：%+v", env.Result)
	}

	out, _, exit = runCLI("--contains", " ", "--json", p)
	if exit != 0 {
		t.Fatalf("非空空白应为成功，exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Events[0].Message != "hello world" {
		t.Fatalf("空白针应字面匹配：%+v", env.Result)
	}

	out, _, exit = runCLI("--contains", "a.b", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Events[0].Message != "a.b" {
		t.Fatalf("正则字符按字面：%+v", env.Result)
	}

	out, _, exit = runCLI("--contains", "完成", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Events[0].Message != "完成" {
		t.Fatalf("Unicode：%+v", env.Result)
	}

	out, errb, exit = runCLI("--json", "--contains=", p)
	if exit != core.ExitInvalidInput {
		t.Fatalf("--contains= 应为 3，得到 %d out=%s err=%s", exit, out, errb)
	}
}

func TestContainsAndLevelZeroMatchStdinAndJSONL(t *testing.T) {
	p := writeLog(t, ""+
		"2026-01-02T00:00:00Z INFO needle\n"+
		"2026-01-02T00:00:01Z ERROR other\n"+
		"2026-01-02T00:00:02Z ERROR needle\n")

	out, errb, exit := runCLI("--level", "error", "--contains", "needle", "--json", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Scanned != 3 || env.Result.Matched != 1 || env.Result.Events[0].Message != "needle" {
		t.Fatalf("AND：%+v", env.Result)
	}
	if env.Result.Level == nil || *env.Result.Level != "error" || env.Result.Contains == nil || *env.Result.Contains != "needle" {
		t.Fatalf("%+v", env.Result)
	}

	out, _, exit = runCLI("--contains", "missing-needle", "--json", p)
	if exit != 0 {
		t.Fatalf("0 命中应成功，exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 0 || len(env.Result.Events) != 0 || env.Result.Scanned != 3 {
		t.Fatalf("%+v", env.Result)
	}
	if !strings.Contains(out, `"contains": "missing-needle"`) {
		t.Fatalf("0 命中仍应写出 contains：%s", out)
	}

	stdin := bytes.NewReader([]byte("2026-01-02T00:00:00Z INFO from-stdin-needle\n2026-01-02T00:00:01Z INFO other\n"))
	out, errb, exit = runCLIStdin(stdin, "--contains", "needle", "--json", "-")
	if exit != 0 {
		t.Fatalf("stdin exit=%d err=%q out=%s", exit, errb, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Matched != 1 || env.Result.Events[0].Message != "from-stdin-needle" || env.Result.Path != "-" {
		t.Fatalf("stdin：%+v", env.Result)
	}

	human, _, exit := runCLI("--contains", "needle", p)
	if exit != 0 || strings.Contains(human, "other") || !strings.Contains(human, "needle") {
		t.Fatalf("人类轨：exit=%d %q", exit, human)
	}

	now := time.Date(2026, 10, 23, 12, 0, 0, 0, time.UTC)
	ctl := fakeFollowClock(now)
	out, errb, exit = runCLIWith(now, ctl, nil, "--json", "-f", "--idle-timeout", "50ms", "--contains", "needle", p)
	if exit != 0 {
		t.Fatalf("JSONL exit=%d err=%q out=%s", exit, errb, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("只应为两条命中，不得另写汇总：%d\n%s", len(envs), out)
	}
	if envs[0].Result == nil || envs[0].Result.Matched != 1 || envs[0].Result.Contains == nil || *envs[0].Result.Contains != "needle" {
		t.Fatalf("第1行 %+v", envs[0].Result)
	}
	if envs[0].Result.Events[0].Message != "needle" || envs[0].Result.Scanned != 3 {
		t.Fatalf("初始快照 scanned 含未命中：%+v", envs[0].Result)
	}
	if envs[1].Result == nil || envs[1].Result.Matched != 2 || envs[1].Result.Contains == nil || *envs[1].Result.Contains != "needle" {
		t.Fatalf("第2行 %+v", envs[1].Result)
	}
	if envs[1].Result.Events[0].Level != "error" {
		t.Fatalf("第二条应是 ERROR needle：%+v", envs[1].Result.Events)
	}
}
