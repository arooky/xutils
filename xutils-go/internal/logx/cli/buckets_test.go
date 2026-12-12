package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestBucketHelpExample(t *testing.T) {
	t.Chdir(t.TempDir())
	const path = "samples/fixtures/logx/app.log"
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		t.Fatal(err)
	}
	writeFile(t, path, "INFO 无时间\r\n1969-12-31T23:59:59.999999999Z WARN 甲\r\n1970-01-01T08:05:00+08:00 WARN 乙\n")
	args := []string{"--stats", "--bucket", "5m", path}
	help, _, _ := runCLI("--help")
	if !strings.Contains(help, "logx "+strings.Join(args, " ")) {
		t.Fatal("缺少时间桶示例")
	}
	out, diag, code := runCLI(args...)
	want := "扫描\t3\n命中\t3\n级别\tinfo\t1\n级别\twarn\t2\n来源\t\"" + path + "\"\t3\n时间桶\t每 300 秒（UTC）\t无时间 1 次命中\n起点\t1969-12-31T23:55:00Z\t1\n起点\t1970-01-01T00:05:00Z\t1\n"
	if code != 0 || diag != "" || out != want {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	out, diag, code = runCLI(append(args, "-q")...)
	if code != 0 || diag != "" || out != "3\n" {
		t.Fatal(out, diag)
	}
}

func TestBucketsFilteredAndGrouped(t *testing.T) {
	const data = `{"time":"2026-10-03T08:05:00+08:00","s":"乙","msg":"hit"}
{"s":"乙","msg":"hit"}
{"time":"2026-10-03T00:04:59.999999999Z","s":"甲","msg":"hit"}
{"time":"2026-10-03T00:00:00Z","s":"甲","msg":"hit"}
{"time":"2026-10-03T00:00:01Z","s":"乙","msg":"hit"}
{"time":"2026-10-03T00:05:00.000000001Z","s":"丙","msg":"hit"}
{"time":"2026-10-03T00:05:00Z","s":"丙","msg":"context"}`
	args := []string{"--input-format", "jsonl", "--stats", "--bucket", "300s", "--group-by", "s", "--top", "1", "--contains", "hit", "-C", "1", "--since", "2026-10-03", "--until", "2026-10-03T00:05:00Z", "-"}
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), append(args, "-q", "--json")...)
	if code != 0 || diag != "" {
		t.Fatal(out, diag)
	}
	r := decodeEnvelope(t, out).Result
	if r == nil || r.Scanned != 7 || r.Matched != 4 || len(r.Events) != 0 || r.Stats == nil || r.Stats.ByField == nil || *r.Stats.ByField.Groups[0].Value != "乙" || r.Stats.ByField.Omitted != 2 {
		t.Fatal(out)
	}
	got, err := json.Marshal(r.Stats.ByTime)
	want := `{"seconds":300,"untimed":0,"buckets":[{"start":"2026-10-03T00:00:00Z","count":3,"by_field":{"distinct":2,"omitted":1,"groups":[{"type":"string","value":"甲","count":2}]}},{"start":"2026-10-03T00:05:00Z","count":1,"by_field":{"distinct":1,"omitted":0,"groups":[{"type":"string","value":"乙","count":1}]}}]}`
	if err != nil || string(got) != want {
		t.Fatal(out, err)
	}
	out, diag, code = runCLIStdin(bytes.NewReader([]byte(data)), args...)
	if code != 0 || diag != "" || !strings.Contains(out, "起点\t2026-10-03T00:00:00Z\t3\n桶内\t展示 1/2 组\t未展示 1 次命中\n分组\tstring\t\"甲\"\t2\n") {
		t.Fatal(out, diag)
	}
}

func TestBucketEmptyUntimedAndLateErrors(t *testing.T) {
	args := []string{"--json", "--stats", "--input-format", "jsonl", "--bucket", "24h", "-"}
	for _, data := range []string{"", `{"msg":"无时间"}`} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), args...)
		r := decodeEnvelope(t, out).Result
		if code != 0 || diag != "" || r == nil || r.Stats.ByTime.Untimed != r.Matched || !strings.Contains(out, `"buckets": []`) {
			t.Fatal(out, diag)
		}
	}
	for _, data := range []string{"{\"time\":\"2026-10-03T00:00:00Z\",\"msg\":\"hit\"}\n{", `{"time":"0000-01-01T00:00:00+08:00","msg":"hit"}`} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), args...)
		if code != 3 || diag == "" || decodeEnvelope(t, out).Result != nil {
			t.Fatal(out, diag)
		}
	}
	out, diag, code := runCLIStdin(bytes.NewReader(nil), "--stats", "--json", "-")
	if code != 0 || diag != "" || strings.Contains(out, "by_time") {
		t.Fatal(out, diag)
	}
}

func TestBucketFailuresBeforeInput(t *testing.T) {
	for code, flags := range map[int][]string{2: {"--bucket 5m", "--stats -f --bucket 5m", "--stats --bucket 5m --bucket 1h", "--stats --bucket", "--stats --bucket 1s --top 1"}, 3: {"--stats --bucket=", "--stats --bucket -1m", "--stats --bucket 0s", "--stats --bucket 1500ms", "--stats --bucket 24h1s", "--stats --bucket 1d"}} {
		for _, raw := range flags {
			reader := new(countingReader)
			args := append([]string{"--json", "-"}, strings.Fields(raw)...)
			out, diag, got := runCLIWith(time.Time{}, fakeFollowClock(time.Unix(1, 0)), reader, args...)
			if got != code || reader.reads != 0 || diag == "" || decodeEnvelope(t, out).Result != nil {
				t.Fatalf("%v: %d %s %s", args, got, out, diag)
			}
		}
	}
}

func TestBucketRepeatedFilesAndOutputFailure(t *testing.T) {
	path := writeLog(t, "2026-10-10T01:00:00Z INFO a\n")
	args := []string{"--stats", "--bucket", "5m", path, path}
	out, diag, code := runCLI(append(args, "--json")...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r.Matched != 2 || r.Stats.ByTime.Buckets[0].Count != 2 || r.Stats.BySource[path] != 2 {
		t.Fatal(out, diag)
	}
	for _, extra := range [][]string{nil, {"--json"}} {
		w := &outputFailureWriter{}
		var err bytes.Buffer
		if got := Run(append(args, extra...), w, &err, nil, false); got != 1 || w.calls != 1 {
			t.Fatal(got, err.String())
		}
	}
}
