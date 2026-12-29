package cli

import (
	"bytes"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

const ratioFlags = "--input-format jsonl --stats --group-by service --ratio-field status=503"

func TestRatioBaseline(t *testing.T) {
	out, diag, code := runCLI(strings.Fields(ratioFlags + " testdata/requests.jsonl")...)
	want := "分组\tstring\t\"api\"\t2/3\t66.67%\n分组\tstring\t\"web\"\t1/1\t100.00%\n"
	if code != 0 || diag != "" || !strings.HasSuffix(out, want) {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	verbose, progress, code := runCLI(strings.Fields(ratioFlags + " -vv --no-color testdata/requests.jsonl")...)
	if code != 0 || verbose != out || !strings.Contains(progress, "scanned=4 matched=4") || strings.Contains(progress, "503") {
		t.Fatal(verbose, progress)
	}
}

func TestRatioHelpExampleAndPipe(t *testing.T) {
	testGroupExampleAndPipe(t, ratioFlags+" --json requests.jsonl", "ratio_json.golden",
		ratioFlags+" --no-color -", "ratio_human.golden")
}

func TestRatioExplainsDenominator(t *testing.T) {
	for _, tc := range []struct {
		flags    string
		filtered bool
		fraction string
		omitted  int
	}{
		{"--top 1", false, "2/3", 1},
		{"--field service=api", false, "2/3", 0},
		{"--field status=503 --top 1", true, "2/2", 1},
		{"--field service=api --field status=200", true, "0/1", 0},
	} {
		args := strings.Fields(ratioFlags + " " + tc.flags + " testdata/requests.jsonl")
		out, diag, code := runCLI(args...)
		if code != 0 || diag != "" || !strings.Contains(out, "筛选后组内命中") ||
			strings.Contains(out, "已用 --field") != tc.filtered || strings.Contains(out, "503") ||
			strings.Contains(out, "排名") != strings.Contains(tc.flags, "--top") ||
			!strings.Contains(out, "\"api\"\t"+tc.fraction+"\t") {
			t.Fatalf("%v: %q %q", args, out, diag)
		}
		data, diag, code := runCLI(append(args, "--json")...)
		f := decodeEnvelope(t, data).Result.Stats.ByField
		if code != 0 || diag != "" || f.RatioKeyFiltered == nil || *f.RatioKeyFiltered != tc.filtered ||
			f.Omitted != tc.omitted {
			t.Fatalf("%v: %s", args, data)
		}
	}
	// 只检查顶层字面键，重复的冲突条件没有命中也能解释分母。
	out, diag, code := runCLI(strings.Fields(ratioFlags + " --field=status=200 --field=status=503 --json testdata/requests.jsonl")...)
	result := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || result.Matched != 0 || result.Stats.ByField.RatioKeyFiltered == nil || !*result.Stats.ByField.RatioKeyFiltered {
		t.Fatal(out, diag)
	}
}

func TestRatioFilteredFilesAndTop(t *testing.T) {
	path := filepath.Join(t.TempDir(), "请求 乙.jsonl")
	writeFile(t, path, "\ufeff"+`{"service":"api","status":200,"msg":"完成"}`+"\r\n"+
		`{"service":"web","status":503,"msg":"重试"}`+"\r"+
		`{"service":"web","msg":"完成"}`)
	args := append(strings.Fields(ratioFlags), "testdata/requests.jsonl", path)
	out, diag, code := runCLI(append(args, "--json", "-q", "--top", "1", "-C1", "--field", "msg=完成")...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r == nil || r.Scanned != 7 || r.Matched != 3 || len(r.Events) != 0 ||
		r.Stats.BySource[path] != 2 || len(r.Fields) != 1 || r.Fields[0] != "msg=完成" {
		t.Fatal(out, diag)
	}
	f := r.Stats.ByField
	if f == nil || f.RatioKey != "status" || f.Distinct != 2 || f.Omitted != 1 || len(f.Groups) != 1 {
		t.Fatal(out)
	}
	g := f.Groups[0]
	if *g.Value != "api" || g.Count != 2 || g.GroupRatio == nil || g.RatioCount != 0 || g.RatioPct != 0 {
		t.Fatal(out)
	}
	out, diag, code = runCLI(append(args, "--field=service=api", "--json")...)
	g = decodeEnvelope(t, out).Result.Stats.ByField.Groups[0]
	if code != 0 || diag != "" || *g.Value != "api" || g.Count != 4 || g.RatioCount != 2 || g.RatioPct != 50 {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLI(append(args, "--top=1", "-q")...)
	if code != 0 || out != "7\n" || diag != "" {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLI(append(args, "--contains=无", "--json")...)
	r = decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r.Matched != 0 || r.Stats.ByField.Distinct != 0 ||
		r.Stats.ByField.Groups == nil || len(r.Stats.ByField.Groups) != 0 || r.Stats.ByField.RatioKey != "status" {
		t.Fatal(out, diag)
	}
}

func TestRatioTypesAndOrder(t *testing.T) {
	const data = `{"msg":"x","status":false}
{"msg":"x","service":null,"status":"503"}
{"msg":"x","service":"","status":200,"status":503}
{"msg":"x","service":1,"status":503.0}
{"msg":"x","service":"1","status":null}
{"msg":"x","service":"1","status":{"private":"hidden"}}
{"msg":"x","service":"1","status":[503]}
{"msg":"x","service":"1"}`
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), strings.Fields(ratioFlags+" --top 4 -")...)
	want := `字段	"service"	展示 4/5 组	未展示 1 次命中
占比字段	"status"	符合次数/筛选后组内命中	百分比
排名	--top 按筛选后组内命中数降序排列
分组	string	"1"	0/4	0.00%
分组	missing	-	0/1	0.00%
分组	null	-	1/1	100.00%
分组	number	1	0/1	0.00%
`
	if code != 0 || diag != "" || !strings.HasSuffix(out, want) || strings.Contains(out, "hidden") {
		t.Fatal(out, diag)
	}
	for _, cond := range []string{"s.t=", "flag=true", "key=private=token"} {
		const row = `{"msg":"hidden","s.t":"","flag":true,"key":"private=token"}`
		out, diag, code = runCLIStdin(bytes.NewReader([]byte(row)), "--input-format=jsonl", "--stats", "--group-by=service", "--ratio-field="+cond, "--json", "-vv", "-")
		if code != 0 || diag != "" || strings.Contains(out+diag, "private") || strings.Contains(out+diag, "hidden") ||
			decodeEnvelope(t, out).Result.Stats.ByField.Groups[0].RatioCount != 1 {
			t.Fatal(out, diag)
		}
	}
	out, diag, code = runCLIStdin(bytes.NewReader([]byte(data)), "--input-format=jsonl", "--stats", "--group-by=service", "--json", "-")
	if code != 0 || diag != "" || strings.Contains(out, "ratio_") {
		t.Fatal(out, diag)
	}
}

func TestRatioRejectsBeforeInput(t *testing.T) {
	const base = "--input-format jsonl --stats --group-by service --ratio-field"
	for want, cases := range map[int][]string{
		2: {base, "--stats --group-by service --ratio-field x=y", "--input-format jsonl --ratio-field x=y --stats",
			"--input-format jsonl --group-by service --ratio-field x=y", ratioFlags + " --ratio-field x=y",
			ratioFlags + " --group-with x", ratioFlags + " --bucket 5m", ratioFlags + " " + compareFlags,
			ratioFlags + " -f", ratioFlags + " --group-by x", ratioFlags + " --top 1 --top 2"},
		3: {base + "=", base + " =private", base + " private", ratioFlags + " --top 0"},
	} {
		for _, flags := range cases {
			reader := new(countingReader)
			args := append([]string{"--json", "-"}, strings.Fields(flags)...)
			out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Time{}), reader, args...)
			env := decodeEnvelope(t, out)
			if reader.reads != 0 || code != want || diag == "" || strings.Contains(out+diag, "private") ||
				env.Result != nil || env.Error == nil || env.Error.Code != map[int]string{2: "usage_error", 3: "invalid_input"}[want] {
				t.Fatalf("%s %d %s %s", flags, code, out, diag)
			}
		}
	}
}

func TestRatioNoPartialOutput(t *testing.T) {
	const valid = "{\"service\":\"private\",\"msg\":\"完成\",\"status\":503}\n"
	for kind, tail := range map[string]string{
		"invalid_record": "!", "invalid_encoding": "\xff", "binary_file": "\x00",
		"invalid_input": `{"msg":"x","service":"` + strings.Repeat("a", 4<<20) + `"}`,
	} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(valid+tail)), strings.Fields(ratioFlags+" --top=1 --json -")...)
		env := decodeEnvelope(t, out)
		if code != 3 || env.Error == nil || env.Error.Code != kind || env.Result != nil || strings.Contains(out+diag, "private") {
			t.Fatal(kind, code, out, diag)
		}
	}
	for _, extra := range []string{"", " --json"} {
		w := &outputFailureWriter{short: true}
		var diag bytes.Buffer
		code := Run(strings.Fields(ratioFlags+" -"+extra), w, &diag, strings.NewReader(valid), false)
		if code != 1 || w.calls != 1 || !strings.Contains(diag.String(), "short write") {
			t.Fatal(code, w.calls, diag.String())
		}
	}
}
