package cli

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

const pairFlags = "--input-format jsonl --stats --group-by service --group-with status"

func TestPairHelpExampleAndPipe(t *testing.T) {
	testGroupExampleAndPipe(t, pairFlags+" --top 1 requests.jsonl", "pair_human.golden",
		pairFlags+" --top 1 --json -q -vv -", "pair_json.golden")
}

func testGroupExampleAndPipe(t *testing.T, example, fileGolden, pipe, pipeGolden string) {
	t.Helper()
	bin := os.Getenv("LOGX_BIN")
	if bin == "" {
		bin = filepath.Join(t.TempDir(), "logx")
		if runtime.GOOS == "windows" {
			bin += ".exe"
		}
		if out, err := exec.Command("go", "build", "-o", bin, "../../../cmd/logx").CombinedOutput(); err != nil {
			t.Fatalf("构建失败 %v %s", err, out)
		}
	}
	if help, _, _ := runCLI("--help"); !strings.Contains(help, "logx "+example) {
		t.Fatal("帮助缺少示例", example)
	}
	read := func(name string) []byte {
		data, err := os.ReadFile(filepath.Join("testdata", name))
		if err != nil {
			t.Fatal(err)
		}
		return bytes.ReplaceAll(data, []byte("\r\n"), []byte("\n"))
	}
	for _, tc := range []struct{ args, golden string }{
		{example, fileGolden},
		{pipe, pipeGolden},
	} {
		ctx, cancel := context.WithTimeout(t.Context(), 10*time.Second)
		cmd := exec.CommandContext(ctx, bin, strings.Fields(tc.args)...)
		cmd.Dir = "testdata"
		cmd.Stdin = bytes.NewReader(read("requests.jsonl"))
		var diag bytes.Buffer
		cmd.Stderr = &diag
		out, err := cmd.Output()
		cancel()
		if err != nil || diag.Len() != 0 || !bytes.Equal(out, read(tc.golden)) {
			t.Fatalf("%s %v %s %s", tc.args, err, out, diag.String())
		}
	}
}

func TestPairFilesAndFiltering(t *testing.T) {
	data, err := os.ReadFile("testdata/requests.jsonl")
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "服务 统计.jsonl")
	lines := strings.Split(strings.TrimSpace(strings.ReplaceAll(string(data), "\r\n", "\n")), "\n")
	writeFile(t, path, "\ufeff"+lines[0]+"\r\n"+lines[1]+"\n"+lines[2]+"\r"+lines[3])
	args := append(strings.Fields(pairFlags), path, path)
	out, diag, code := runCLI(append(args, "--json")...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r == nil || r.Scanned != 8 || r.Matched != 8 || r.Stats.BySource[path] != 8 || r.Stats.ByField != nil {
		t.Fatal(out, diag)
	}
	p := r.Stats.ByPair
	if p == nil || p.Top != nil || p.Distinct != 3 || p.Omitted != 0 || len(p.Groups) != 3 {
		t.Fatal(out)
	}
	for i, expected := range []string{"api/503/4", "api/200/2", "web/503/2"} {
		g := p.Groups[i]
		if fmt.Sprintf("%s/%s/%d", *g.Values[0].Value, *g.Values[1].Value, g.Count) != expected {
			t.Fatal(out)
		}
	}
	out, diag, code = runCLI(append(args, "--field", "service=api", "--contains", "重试", "-C1", "-q", "-vv", "--no-color")...)
	if code != 0 || out != "4\n" || diag != "" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	out, diag, code = runCLI(append(args, "--level=error", "--json")...)
	r = decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r.Matched != 0 || r.Stats.ByPair.Distinct != 0 || r.Stats.ByPair.Groups == nil || len(r.Stats.ByPair.Groups) != 0 {
		t.Fatal(out, diag)
	}
}

func TestPairTypeAndOrder(t *testing.T) {
	const data = `{"msg":"a","x.y":null,"s,t":""}
{"msg":"a","s,t":""}
{"msg":"a","x.y":"a|b","s,t":"c"}
{"msg":"a","x.y":"a","s,t":"b|c"}
{"msg":"a","x.y":"a","s,t":1}
{"msg":"a","x.y":"a","s,t":1.0}
{"msg":"a","x.y":"a","s,t":1e0}
{"msg":"a","x.y":"a","s,t":"1"}
{"msg":"a","x.y":"a","s,t":true}
{"msg":"a","x.y":"a","s,t":"true"}
{"msg":"a","x.y":[],"s,t":{"private":"hidden"}}
{"msg":"a","x.y":null,"x.y":[1],"s,t":false,"s,t":{}}
{"msg":"a","x.y":1,"s,t":"a"}
{"msg":"a","x.y":"\u001b","s,t":"\t"}`
	const flags = "--input-format jsonl --stats --group-with s,t --group-by x.y --no-color -"
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), strings.Fields(flags)...)
	want := `字段组合	"x.y"	"s,t"	展示 13/13 组	未展示 0 次命中
分组	array	-	object	-	2
分组	missing	-	string	""	1
分组	null	-	string	""	1
分组	number	1	string	"a"	1
分组	string	"\x1b"	string	"\t"	1
分组	string	"a"	boolean	true	1
分组	string	"a"	number	1	1
分组	string	"a"	number	1.0	1
分组	string	"a"	number	1e0	1
分组	string	"a"	string	"1"	1
分组	string	"a"	string	"b|c"	1
分组	string	"a"	string	"true"	1
分组	string	"a|b"	string	"c"	1
`
	if code != 0 || diag != "" || !strings.HasSuffix(out, want) || strings.Contains(out, "hidden") {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	reversed := "--input-format jsonl --stats --group-by s,t --group-with x.y --top 1 --json -"
	out, diag, code = runCLIStdin(bytes.NewReader([]byte(data)), strings.Fields(reversed)...)
	p := decodeEnvelope(t, out).Result.Stats.ByPair
	if code != 0 || diag != "" || p.Fields != [2]string{"s,t", "x.y"} || p.Omitted != 12 || len(p.Groups) != 1 ||
		p.Groups[0].Values[0].Type != "object" || p.Groups[0].Values[1].Type != "array" || p.Groups[0].Values[0].Value != nil {
		t.Fatal(out, diag)
	}
}

func TestPairRejectsBeforeInput(t *testing.T) {
	for want, cases := range map[int][]string{
		2: {"--stats --group-by a --group-with b", "--input-format jsonl --group-by a --group-with b",
			"--input-format jsonl --stats --group-with b", "--input-format jsonl --stats --group-by a --group-with",
			pairFlags + " --group-by x", pairFlags + " --group-with x", pairFlags + " --top 1 --top 2",
			pairFlags + " --bucket 1s", pairFlags + " " + compareFlags, pairFlags + " -f"},
		3: {"--input-format jsonl --stats --group-by= --group-with b", "--input-format jsonl --stats --group-by a --group-with=",
			"--input-format jsonl --stats --group-by a --group-with a", pairFlags + " --top 0", pairFlags + " --top 65537"},
	} {
		for _, flags := range cases {
			reader := new(countingReader)
			args := append([]string{"--json", "-"}, strings.Fields(flags)...)
			out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Time{}), reader, args...)
			env := decodeEnvelope(t, out)
			if reader.reads != 0 || code != want || diag == "" || env.Result != nil || env.Error == nil ||
				env.Error.Code != map[int]string{2: "usage_error", 3: "invalid_input"}[want] {
				t.Fatalf("%s %d %s %s", flags, code, out, diag)
			}
		}
	}
}

func TestPairLateErrorsAndOutputFailure(t *testing.T) {
	const valid = "{\"msg\":\"ok\",\"service\":\"private\",\"status\":503}\n"
	for kind, tail := range map[string]string{
		"invalid_record": "!", "invalid_encoding": "\xff", "binary_file": "\x00",
		"invalid_input": `{"msg":"ok","status":"` + strings.Repeat("x", 4<<20) + `"}`,
	} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(valid+tail)), strings.Fields(pairFlags+" --top 1 --json -")...)
		env := decodeEnvelope(t, out)
		if code != 3 || env.Result != nil || env.Error == nil || env.Error.Code != kind || strings.Contains(out+diag, "private") {
			t.Fatalf("%s %d %s %s", kind, code, out, diag)
		}
	}
	for _, extra := range []string{"", " --json"} {
		w := &outputFailureWriter{short: true}
		var diag bytes.Buffer
		code := Run(strings.Fields(pairFlags+" -"+extra), w, &diag, strings.NewReader(valid), false)
		if code != 1 || w.calls != 1 || !strings.Contains(diag.String(), "short write") {
			t.Fatalf("写出失败 %d %d %s", code, w.calls, diag.String())
		}
	}
}
