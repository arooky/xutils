package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestGroupedStatsHelpExample(t *testing.T) {
	const path = "samples/fixtures/logx-jsonl/app.jsonl"
	t.Chdir(t.TempDir())
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		t.Fatal(err)
	}
	writeFile(t, path, `{"time":"2026-11-20T00:00:00Z","level":"WARN","msg":"重试"}`)
	args := []string{"--input-format", "jsonl", "--stats", "--group-by", "level", "--top", "5", path}
	help, _, _ := runCLI("--help")
	if !strings.Contains(help, "logx "+strings.Join(args, " ")) {
		t.Fatal("帮助缺少统计示例")
	}
	out, diag, code := runCLI(args...)
	want := "扫描\t1\n命中\t1\n级别\twarn\t1\n来源\t\"" + path + "\"\t1\n字段\t\"level\"\t展示 1/1 组\t未展示 0 次命中\n分组\tstring\t\"WARN\"\t1\n"
	if code != 0 || diag != "" || out != want {
		t.Fatalf("%d %q %q", code, out, diag)
	}
}

func TestGroupedStatsTypes(t *testing.T) {
	const data = `{"msg":"a","a.b":"1"}
{"msg":"a","a.b":1}
{"msg":"a","a.b":1.0}
{"msg":"a","a.b":1e0}
{"msg":"a","a.b":9007199254740993}
{"msg":"a","a.b":true}
{"msg":"a","a.b":"true"}
{"msg":"a","a.b":""}
{"msg":"a","a.b":null}
{"msg":"a","a.b":[]}
{"msg":"a","a.b":["secret"]}
{"msg":"a","a.b":{"x":"secret"}}
{"msg":"a","a.b":{}}
{"msg":"a","a":{"b":1}}
{"msg":"a","a.b":false,"a.b":"中\u6587"}
{"msg":"a","a.b":"中文"}`
	args := []string{"--input-format", "jsonl", "--stats", "--group-by", "a.b", "--json", "-"}
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), args...)
	if code != 0 || diag != "" || strings.Contains(out, "secret") {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	r := decodeEnvelope(t, out).Result
	if r == nil || r.Matched != 16 || r.Stats == nil || r.Stats.ByField == nil || r.Stats.BySource["-"] != 16 || r.Stats.ByLevel["unknown"] != 16 || len(r.Events) != 0 {
		t.Fatal(out)
	}
	f := r.Stats.ByField
	got, err := json.Marshal(f)
	want := `{"field":"a.b","top":null,"distinct":13,"omitted":0,"groups":[{"type":"array","value":null,"count":2},{"type":"object","value":null,"count":2},{"type":"string","value":"中文","count":2},{"type":"boolean","value":"true","count":1},{"type":"missing","value":null,"count":1},{"type":"null","value":null,"count":1},{"type":"number","value":"1","count":1},{"type":"number","value":"1.0","count":1},{"type":"number","value":"1e0","count":1},{"type":"number","value":"9007199254740993","count":1},{"type":"string","value":"","count":1},{"type":"string","value":"1","count":1},{"type":"string","value":"true","count":1}]}`
	if err != nil || string(got) != want {
		t.Fatalf("分组结果不符 %s %v", got, err)
	}
}

func TestGroupedMultiInputAndEmpty(t *testing.T) {
	a := writeLog(t, "{\"msg\":\"hit\",\"service\":\"甲\",\"n\":1}\r\n{\"msg\":\"context\",\"service\":\"丙\"}\n")
	b := writeLog(t, "{\"msg\":\"hit\",\"service\":\"乙\",\"n\":\"1\"}\n{\"msg\":\"hit\",\"service\":\"丙\",\"n\":2}")
	args := []string{"--input-format", "jsonl", "--stats", "--group-by", "service", "--top", "1", "--field", "n=1", "-C", "1", a, b, a, b}
	out, diag, code := runCLI(append(args, "--json")...)
	if code != 0 || diag != "" {
		t.Fatal(diag)
	}
	r := decodeEnvelope(t, out).Result
	if r == nil || r.Matched != 4 || r.Scanned != 8 || r.BeforeContext == nil || *r.BeforeContext != 1 || r.Stats.BySource[a] != 2 || r.Stats.BySource[b] != 2 {
		t.Fatal(out)
	}
	f := r.Stats.ByField
	if f == nil || *f.Top != 1 || f.Omitted != 2 || f.Distinct != 2 || len(f.Groups) != 1 || *f.Groups[0].Value != "乙" || f.Groups[0].Count != 2 {
		t.Fatal(out)
	}
	out, diag, code = runCLI(append(args, "-q")...)
	if code != 0 || diag != "" || out != "4\n" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	out, diag, code = runCLI(append(args, "--json", "--contains", "absent")...)
	r = decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r.Matched != 0 || r.Stats.ByField.Distinct != 0 || !strings.Contains(out, `"groups": []`) {
		t.Fatal(out, diag)
	}
}

func TestGroupingFailuresBeforeInput(t *testing.T) {
	for _, tc := range []struct {
		flags string
		code  int
	}{
		{"--stats --group-by x", 2}, {"--input-format jsonl --group-by x", 2},
		{"--input-format jsonl --stats --top 2", 2}, {"--input-format jsonl --stats --group-by x --group-by y", 2},
		{"--input-format jsonl --stats --group-by x --top 2 --top 3", 2}, {"--input-format jsonl --stats --group-by x -f", 2},
		{"--input-format jsonl --stats --group-by=", 3}, {"--input-format jsonl --stats --group-by x --top=", 3},
		{"--input-format jsonl --stats --group-by x --top 0", 3}, {"--input-format jsonl --stats --group-by x --top -1", 3},
		{"--input-format jsonl --stats --group-by x --top 65537", 3}, {"--input-format jsonl --stats --group-by x --top 2.5", 3},
		{"--input-format jsonl --stats --group-by x --top 18446744073709551616", 3},
		{"--input-format jsonl --stats --group-by", 2}, {"--input-format jsonl --stats --group-by x --top", 2},
	} {
		reader := new(countingReader)
		args := append([]string{"--json", "-"}, strings.Fields(tc.flags)...)
		out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Time{}), reader, args...)
		if code != tc.code || reader.reads != 0 || diag == "" || decodeEnvelope(t, out).Result != nil {
			t.Fatalf("%v: %d %s %s", args, code, out, diag)
		}
	}
}

func TestGroupingOverflowNoPartialResult(t *testing.T) {
	var data bytes.Buffer
	for i := 0; i <= 65536; i++ {
		fmt.Fprintf(&data, "{\"msg\":\"x\",\"id\":\"secret%d\"}\n", i)
	}
	args := []string{"--input-format", "jsonl", "--stats", "--group-by", "id", "--top", "1", "--json", "-"}
	out, diag, code := runCLIStdin(bytes.NewReader(data.Bytes()), args...)
	env := decodeEnvelope(t, out)
	if code != 3 || env.Result != nil || env.Error.Code != "invalid_input" || strings.Contains(out+diag, "secret") {
		t.Fatalf("超限判断失败 %d %s %s", code, out, diag)
	}
	out, diag, code = runCLIStdin(bytes.NewReader([]byte("{\"msg\":\"ok\",\"id\":1}\n{\"msg\":false}")), args...)
	env = decodeEnvelope(t, out)
	if code != 3 || env.Result != nil || env.Error.Code != "invalid_record" {
		t.Fatalf("%d %s %s", code, out, diag)
	}
}

func TestGroupQuotedOutputAndWriteFailure(t *testing.T) {
	args := []string{"--input-format", "jsonl", "--stats", "--group-by", "k", "--top", "65536", "-"}
	const body = `{"msg":"a","k":"x\t\u001by"}`
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(body)), args...)
	if code != 0 || diag != "" || !strings.Contains(out, `"x\t\x1by"`) || strings.ContainsRune(out, 27) {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	for _, extra := range [][]string{nil, {"--json"}} {
		w := &outputFailureWriter{}
		var err bytes.Buffer
		if status := Run(append(args, extra...), w, &err, strings.NewReader(body), false); status != 1 || w.calls != 1 {
			t.Fatalf("写入失败处理 %d %s", status, err.String())
		}
	}
}
