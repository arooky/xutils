package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"
)

func TestFieldQuery(t *testing.T) {
	const body = `{"msg":"前"}
{"msg":"目标","a.b":"错","a.b":"中\u6587=x","num":9007199254740993,"flag":true,"empty":""}
{"msg":"中","a":{"b":"中文=x"}}
{"msg":"目标","a.b":"中文=x","num":"9007199254740993","flag":"true","empty":""}
{"msg":"目标","a.b":"中文=x","num":9007199254740993.0,"flag":true,"empty":""}
`
	fields := []string{"a.b=中文=x", "num=9007199254740993", "flag=true", "empty="}
	args := []string{"--input-format", "jsonl", "--json", "--contains", "目", "--regex", "标$", "-C", "1", "-"}
	for _, condition := range fields {
		args = append(args, "--field", condition)
	}
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(body)), args...)
	if code != 0 || diag != "" {
		t.Fatalf("字段筛选失败：%d %s", code, diag)
	}
	r := decodeEnvelope(t, out).Result
	if r == nil || r.Stats != nil || r.Matched != 2 || r.Scanned != 5 || len(r.Events) != 5 || !reflect.DeepEqual(r.Fields, fields) {
		t.Fatal(out)
	}
	stream, diag, code := runCLIStdin(bytes.NewReader([]byte(body)), append(args, "-f")...)
	if code != 0 || diag != "" {
		t.Fatalf("跟随失败：%d %s", code, diag)
	}
	lines := decodeJSONL(t, stream)
	if len(lines) != len(r.Events) {
		t.Fatal(stream)
	}
	for i, event := range r.Events {
		want := "context"
		if i == 1 || i == 3 {
			want = "match"
		}
		row := lines[i].Result
		if event.Line != i+1 || event.Role != want || row == nil || row.Matched != (i+1)/2 || len(row.Events) != 1 || !reflect.DeepEqual(row.Events[0], event) || !reflect.DeepEqual(row.Fields, fields) {
			t.Fatalf("第 %d 行差异：%s", i+1, stream)
		}
	}
}

func TestFieldScalars(t *testing.T) {
	body := `{"msg":"缺键"}
{"msg":"空值","a":null}
{"msg":"数组","a":[]}
{"msg":"对象","a":{}}
{"msg":"字符串","a":"null"}
{"msg":"布尔","a":false}
{"msg":"空串","a":""}
{"msg":"空白","a":" x "}
{"msg":"大写键","A":"x"}
`
	for _, tc := range []struct{ value, want string }{
		{"null", "字符串\n"}, {"", "空串\n"}, {"{}", ""}, {"[]", ""}, {"false", "布尔\n"}, {" x ", "空白\n"}, {"x", ""},
	} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(body)), "--input-format", "jsonl", "--field=a="+tc.value, "-q", "-")
		if code != 0 || diag != "" || out != tc.want {
			t.Errorf("%q：%d %q %q", tc.value, code, out, diag)
		}
	}
}

func TestFieldStatsHelpExample(t *testing.T) {
	const path = "samples/fixtures/logx-jsonl/app.jsonl"
	t.Chdir(t.TempDir())
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		t.Fatal(err)
	}
	writeFile(t, path, `{"time":"2026-11-20T00:00:00Z","level":"WARN","msg":"重试"}`)
	args := []string{"--input-format", "jsonl", "--field", "level=WARN", "--stats", path}
	help, _, _ := runCLI("--help")
	if !strings.Contains(help, "logx "+strings.Join(args, " ")) {
		t.Fatal("帮助缺少结构化统计示例")
	}
	out, diag, code := runCLI(args...)
	if code != 0 || diag != "" || out != "扫描\t1\n命中\t1\n级别\twarn\t1\n来源\t\""+path+"\"\t1\n" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
}

func TestFieldStats(t *testing.T) {
	a, b := writeLog(t, "INFO started\nERROR failed\nINFO done\n"), writeLog(t, "failed\n")
	args := []string{"--contains", "failed", "-C", "1", "--stats", b, a, a}
	out, diag, code := runCLI(append(args, "--json")...)
	if code != 0 || diag != "" {
		t.Fatalf("%d %q", code, diag)
	}
	r := decodeEnvelope(t, out).Result
	if r == nil || r.Stats == nil || r.Scanned != 7 || r.Matched != 3 || r.Events == nil || len(r.Events) != 0 || r.Fields != nil || r.BeforeContext == nil || *r.BeforeContext != 1 || r.AfterContext == nil || *r.AfterContext != 1 || !reflect.DeepEqual(r.Stats.ByLevel, map[string]int{"error": 2, "unknown": 1}) || !reflect.DeepEqual(r.Stats.BySource, map[string]int{a: 2, b: 1}) {
		t.Fatal(out)
	}
	if out, diag, code = runCLI(append(args, "-q")...); code != 0 || diag != "" || out != "3\n" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	out, diag, code = runCLIStdin(bytes.NewReader([]byte("INFO started\r\n")), "--json", "--stats", "--level", "error", "-")
	if code != 0 || diag != "" || !strings.Contains(out, `"by_level": {}`) || !strings.Contains(out, `"by_source": {}`) {
		t.Fatalf("%d %q %q", code, out, diag)
	}
}

func TestFieldInvalid(t *testing.T) {
	for _, tc := range []struct {
		args []string
		code int
	}{
		{[]string{"--stats", "-f", "-"}, 2}, {[]string{"--field", "item=1", "-"}, 2},
		{[]string{"--input-format", "jsonl", "-", "--field"}, 2},
		{[]string{"--input-format", "jsonl", "--field", "=1", "-"}, 3},
		{[]string{"--input-format", "jsonl", "--field", "ok=x", "--field", "bad", "-"}, 3},
	} {
		reader := new(countingReader)
		out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Time{}), reader, append([]string{"--json"}, tc.args...)...)
		if code != tc.code || diag == "" || reader.reads != 0 || decodeEnvelope(t, out).Result != nil {
			t.Fatalf("%q：%d %s %s 读取次数=%d", tc.args, code, out, diag, reader.reads)
		}
	}
	body := "{\"msg\":\"ok\",\"field\":\"x\"}\n{\"msg\":0,\"field\":\"y\"}\n"
	out, _, code := runCLIStdin(bytes.NewReader([]byte(body)), "--json", "--stats", "--input-format", "jsonl", "--field", "field=x", "-")
	env := decodeEnvelope(t, out)
	if code != 3 || env.Result != nil || env.Error == nil || env.Error.Code != "invalid_record" {
		t.Fatal(out)
	}
}

func TestLogxCompletion(t *testing.T) {
	help, _, _ := runCLI("--help")
	if !strings.Contains(help, "\n  logx --completion bash\n") {
		t.Fatal("帮助缺少补全示例")
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, diag, code := runCLI("--completion", shell)
		equiv, diag2, status := runCLI("--completion=" + shell)
		if code != 0 || status != 0 || diag != "" || diag2 != "" || out != equiv || !strings.HasSuffix(out, "\n") {
			t.Fatalf("%s 补全失败", shell)
		}
		for _, s := range []string{"--field", "--stats", "--bucket", "--compare-window", "--group-by", "--group-with", "--ratio-field", "--top", "--follow", "-C", "--completion", "--input-format", "--level", "jsonl", "fatal"} {
			if !strings.Contains(out, s) {
				t.Errorf("%s 缺 %s", shell, s)
			}
		}
	}
	for _, args := range [][]string{{"--completion"}, {"--completion", "fish"}, {"--completion", "bash", "--help"}, {"--completion=bash", "--completion=bash"}, {"--completion", "zsh", "-"}, {"--completion=pwsh", "--"}} {
		if out, diag, code := runCLI(args...); code != 2 || out != "" || !strings.Contains(diag, "--completion") {
			t.Fatalf("%q：%d %q %q", args, code, out, diag)
		}
	}
}
