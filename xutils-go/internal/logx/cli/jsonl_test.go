package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func jsonlRun(input string, args ...string) (string, string, int) {
	return runCLIWith(time.Now(), steppedCtl(), strings.NewReader(input), append([]string{"--input-format", "jsonl"}, args...)...)
}

func TestJSONLRecords(t *testing.T) {
	raw := `  {"msg":"  雪\n\t\u001b[31m  ","level":"warning","time":"2026-11-20T01:02:03.123456789+08:00","extra":123} `
	body := "\ufeff \r\n" + raw + "\r" + `{"msg":"2026-01-01T00:00:00Z ERROR text","time":null,"level":null}` + "\n" + `{"msg":"old","msg":"","level":"NOTICE"}`
	out, errb, code := jsonlRun(body, "--json", "-")
	var e output.Envelope
	if code != 0 || json.Unmarshal([]byte(out), &e) != nil || e.Result == nil || len(e.Result.Events) != 3 {
		t.Fatalf("%d %s %s", code, out, errb)
	}
	a, b, c := e.Result.Events[0], e.Result.Events[1], e.Result.Events[2]
	if a.Line != 2 || a.Raw != raw || a.Message != "  雪\n\t\x1b[31m  " || a.Level != "warn" || a.Timestamp == nil || *a.Timestamp != "2026-11-20T01:02:03.123456789+08:00" || b.Timestamp != nil || b.Level != "unknown" || b.Message != "2026-01-01T00:00:00Z ERROR text" || c.Line != 4 || c.Level != "unknown" || c.Message != "" {
		t.Fatal(e.Result)
	}
	for _, args := range [][]string{{"-q", "-"}, {"-q", "-f", "-"}, {"-"}} {
		out, _, code = jsonlRun(raw, args...)
		if code != 0 || strings.Count(out, "\n") != 1 || strings.Contains(out, "\x1b") || !strings.Contains(out, `  雪\n\t\x1b[31m  `) {
			t.Fatal(out)
		}
	}
	out, _, code = jsonlRun(`{"msg":""}`, "-q", "-")
	if out != "\n" || code != 0 {
		t.Fatalf("%q %d", out, code)
	}
}

func TestJSONLReject(t *testing.T) {
	for _, bad := range []string{"null", "[]", "1", `{"Msg":"secret"}`, `{"msg":"secret"}{}`, `{"msg":null}`, `{"msg":{"secret":1}}`, `{"msg":"secret","level":1}`, `{"msg":"secret","time":1}`, `{"msg":"secret","time":"2026-01-01"}`, `{"msg":"secret","time":"2026-01-01T00:00:00+24:00"}`, `{"msg":"secret"`, "\xff"} {
		for _, follow := range []bool{false, true} {
			args := []string{"--json", "-"}
			if follow {
				args = append(args, "-f")
			}
			out, errb, code := jsonlRun(`{"msg":"ok"}`+"\n\n"+bad, args...)
			if code != 3 || strings.Contains(out+errb, "secret") {
				t.Fatalf("%d %s %s", code, out, errb)
			}
			var env output.Envelope
			if follow {
				envs := decodeJSONL(t, out)
				if len(envs) != 2 || !envs[0].OK {
					t.Fatalf("%s", out)
				}
				env = envs[1]
			} else if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatal(err)
			}
			if env.OK || env.Result != nil || env.Error == nil {
				t.Fatal(env)
			}
			if bad != "\xff" && (env.Error.Code != "invalid_record" || !strings.Contains(env.Error.Message, "第 3 行")) {
				t.Fatal(env.Error)
			}
		}
	}
}

func TestJSONLOptions(t *testing.T) {
	for _, tc := range []struct {
		args []string
		code int
	}{
		{[]string{"--message-field", "body", "missing"}, 2}, {[]string{"--input-format", "text", "--level-field", "level", "missing"}, 2},
		{[]string{"--input-format", "bad", "missing"}, 3}, {[]string{"--input-format", "jsonl", "--time-field=", "missing"}, 3},
		{[]string{"--input-format", "jsonl", "--time-field", "msg", "missing"}, 3}, {[]string{"missing", "--input-format"}, 2},
		{[]string{"--unknown", "missing"}, 2},
	} {
		_, _, code := runCLI(tc.args...)
		if code != tc.code {
			t.Errorf("%v: %d", tc.args, code)
		}
	}
}

func TestJSONLContextMerge(t *testing.T) {
	dir := t.TempDir()
	a, b := filepath.Join(dir, "a"), filepath.Join(dir, "b")
	writeFile(t, a, `{"m.s":"邻居"}`+"\n"+`{"m.s":"命中一","t":"2026-01-02T00:00:00Z","l":"ERR"}`+"\n")
	writeFile(t, b, `{"m.s":"命中二","t":"2026-01-01T00:00:00Z","l":"error"}`+"\n")
	writeFile(t, filepath.Join(dir, "skip"), "secret\n")
	args := []string{"--message-field", "m.s", "--level-field", "l", "--time-field", "t", "--level", "error", "--since", "2026-01-01", "--until", "2026-01-03", "--contains", "命", "--regex", "^命中", "-C", "1", "--exclude", "skip", "--json"}
	for _, paths := range [][]string{{a, b}, {dir}} {
		out, _, code := jsonlRun("", append(args, paths...)...)
		var env output.Envelope
		if code != 0 || json.Unmarshal([]byte(out), &env) != nil || env.Result == nil {
			t.Fatal(out)
		}
		r := env.Result
		if r.Scanned != 3 || r.Matched != 2 || len(r.Events) != 3 || r.Events[0].Message != "命中二" || r.Events[1].Message != "命中一" || r.Events[2].Role != core.RoleContext {
			t.Fatal(r)
		}
	}
}

func TestJSONLFollowReset(t *testing.T) {
	for _, rotate := range []bool{false, true} {
		path := filepath.Join(t.TempDir(), "test")
		writeFile(t, path, `{"body":"初始"}`+"\n"+`{"body":"`+strings.Repeat("x", 90))
		chinese := "雪"
		ctl := steppedCtl(func() {
			if rotate {
				if err := os.Rename(path, path+".old"); err != nil {
					t.Fatal(err)
				}
			}
			writeFile(t, path, `{"body":"前"}`+"\n"+`{"body":"`+chinese[:1])
		}, appendFile(t, path, chinese[1:]+`"}`+"\n"+`{"body":"后"}`))
		out, errb, code := runCLIWith(time.Now(), ctl, nil, "--input-format", "jsonl", "--message-field", "body", "-f", "-C", "1", "--contains", "雪", "--idle-timeout", "50ms", "--json", path)
		if code != 0 {
			t.Fatal(errb)
		}
		envs := decodeJSONL(t, out)
		if len(envs) != 3 {
			t.Fatal(out)
		}
		for i, v := range []string{"前", "雪", "后"} {
			e := envs[i].Result.Events[0]
			if e.Line != i+1 || e.Message != v || (e.Role == core.RoleMatch) != (i == 1) {
				t.Fatal(e)
			}
		}
	}
}

func TestJSONLStopPrecedence(t *testing.T) {
	path := filepath.Join(t.TempDir(), "log")
	writeFile(t, path, `{"msg":"ok"}`+"\n{")
	for _, mode := range []string{"idle", "timeout", "stop"} {
		stop := make(chan struct{})
		ctl := steppedCtl(func() {
			if mode == "stop" {
				close(stop)
			}
		})
		ctl.Stop = stop
		args := []string{"--input-format", "jsonl", "-f", "--json", path, "--idle-timeout", "30ms"}
		want := 3
		if mode == "timeout" {
			args = append(args, "--timeout", "20ms")
			want = 124
		}
		out, _, code := runCLIWith(time.Now(), ctl, nil, args...)
		if code != want {
			t.Fatalf("%s: %d %s", mode, code, out)
		}
		envs := decodeJSONL(t, out)
		if len(envs) != 2 || !envs[0].OK || envs[1].OK {
			t.Fatal(out)
		}
	}
}

func TestJSONLHelpExamples(t *testing.T) {
	dir := filepath.Join("..", "..", "..", "..", "samples", "fixtures", "logx-jsonl")
	for _, tc := range []struct {
		name string
		args []string
		want string
	}{
		{"app.jsonl", []string{"--input-format", "jsonl", "--level", "warn", "--json"}, "重试"},
		{"custom.jsonl", []string{"--input-format", "jsonl", "--message-field", "body", "-q"}, "完成"},
	} {
		example := "logx " + strings.Join(tc.args, " ") + " samples/fixtures/logx-jsonl/" + tc.name
		if !strings.Contains(helpExamples, example) {
			t.Fatal(example)
		}
		path := filepath.Join(dir, tc.name)
		// 独立克隆未生成夹具时，仍以临时记录执行两条命令。
		if _, err := os.Stat(path); os.IsNotExist(err) {
			path = filepath.Join(t.TempDir(), tc.name)
			if tc.name == "app.jsonl" {
				writeFile(t, path, `{"msg":"重试","level":"warn"}`)
			} else {
				writeFile(t, path, `{"body":"完成"}`)
			}
		}
		out, errb, code := runCLI(append(tc.args, path)...)
		if code != 0 || !strings.Contains(out, tc.want) {
			t.Fatalf("%s: %d %s %s", example, code, out, errb)
		}
	}
}
