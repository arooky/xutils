package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

const compareFlags = "--compare-window 2026-07-26/2026-07-27 --compare-window 2026-07-27/2026-07-28"

func TestCompareHelpExample(t *testing.T) {
	t.Chdir(t.TempDir())
	const path = "samples/fixtures/logx/app.log"
	if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil {
		t.Fatal(err)
	}
	writeFile(t, path, "INFO 无时间\r\n2026-07-26T23:59:59.999999999Z WARN 甲\r\n2026-07-27T08:00:00+08:00 WARN 乙\n2026-07-28T00:00:00Z WARN 丙\n")
	args := strings.Fields("--stats " + compareFlags + " " + path)
	help, _, _ := runCLI("--help")
	if !strings.Contains(help, "logx "+strings.Join(args, " ")) {
		t.Fatal("缺少两窗比较示例")
	}
	out, diag, code := runCLI(args...)
	want := "基线\t[2026-07-26T00:00:00Z, 2026-07-27T00:00:00Z)\t86400 秒\n当前\t[2026-07-27T00:00:00Z, 2026-07-28T00:00:00Z)\t86400 秒\n总体差异\t无时间 1 次命中\t窗外 1 次命中\n次数\t1 → 1\t差值 +0\t变化 0%\n每秒\t1.15741e-05 → 1.15741e-05\t差值 +0\t变化 0%\n"
	if code != 0 || diag != "" || !strings.HasSuffix(out, want) {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLI(append(args, "-q")...)
	if code != 0 || diag != "" || out != "4\n" {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLI(append(args, path, "--json", "-q")...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r == nil || r.Matched != 8 || r.Stats.Comparison.Totals.CurrentCount != 2 || strings.Contains(out, "by_field") || strings.Contains(out, "by_time") {
		t.Fatal(out, diag)
	}
}

func TestCompareGrouped(t *testing.T) {
	const input = `{"time":"1970-01-01T00:00:03Z","s":"1","msg":"hit-secret"}
{"time":"1969-12-31T23:59:58Z","s":1,"msg":"hit-secret"}
{"time":"1970-01-01T00:00:01Z","s":"中\n\u001b","msg":"hit-secret"}
{"time":"1969-12-31T23:59:59.999999999Z","s":"1","msg":"hit-secret"}
{"time":"1970-01-01T00:00:04.999999999Z","s":"1","msg":"hit-secret"}
{"time":"1970-01-01T00:00:00Z","s":"outside","msg":"hit-secret"}
{"time":"1970-01-01T00:00:05Z","s":"outside","msg":"hit-secret"}
{"s":"untimed","msg":"hit-secret"}
{"time":"1970-01-01T00:00:01Z","s":"filtered","msg":"context"}`
	args := strings.Fields("--stats --input-format jsonl --compare-window 1969-12-31T23:59:58Z/1970-01-01 --compare-window 1970-01-01T08:00:01+08:00/1970-01-01T00:00:05Z --group-by s --contains hit -C 1 -")
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(input)), append(args, "-q", "--json")...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r == nil || r.Matched != 8 || r.Scanned != 9 || len(r.Events) != 0 || strings.Contains(out, "secret") || strings.Contains(out, "filtered") {
		t.Fatal(out, diag)
	}
	c := r.Stats.Comparison
	if c == nil || c.Untimed != 1 || c.Outside != 2 || c.Baseline.Seconds != 2 || c.Current.Seconds != 4 || c.Current.Start.Unix() != 1 {
		t.Fatal(out)
	}
	d := c.Totals
	if d.BaselineCount != 2 || d.CurrentCount != 3 || d.CountDelta != 1 || d.BaselinePerSecond != 1 || d.CurrentPerSecond != .75 || d.PerSecondDelta != -.25 || *d.CountChangePct != 50 || *d.RateChangePct != -25 {
		t.Fatal(out)
	}
	f := c.ByField
	if f == nil || f.Field != "s" || f.Added != 1 || f.Removed != 1 || len(f.Groups) != 3 || r.Stats.ByField.Distinct != 5 {
		t.Fatal(out)
	}
	a, b, g := f.Groups[0], f.Groups[1], f.Groups[2]
	if a.Type != "string" || *a.Value != "1" || a.Status != "retained" || *a.Change.CountChangePct != 100 || *a.Change.RateChangePct != 0 ||
		b.Type != "number" || *b.Value != "1" || b.Status != "removed" || *b.Change.CountChangePct != -100 || *b.Change.RateChangePct != -100 ||
		g.Status != "added" || *g.Value != "中\n\x1b" || g.Change.CountChangePct != nil || g.Change.RateChangePct != nil || g.Change.PerSecondDelta != .25 {
		t.Fatal(out)
	}
	out, diag, code = runCLIStdin(bytes.NewReader([]byte(input)), args...)
	if code != 0 || diag != "" || strings.ContainsAny(out, "\x1b") || !strings.Contains(out, "新增\tstring\t\"中\\n\\x1b\"\n次数\t0 → 1\t差值 +1\t变化 无基线") || !strings.Contains(out, "消失\tnumber\t1") {
		t.Fatal(out, diag)
	}
}

func TestCompareEmptyAndLateErrors(t *testing.T) {
	args := strings.Fields("--stats " + compareFlags + " --input-format jsonl --group-by s --json -")
	for _, data := range []string{"", `{"msg":"无时间","s":"a"}`} {
		out, diag, code := runCLIStdin(bytes.NewReader([]byte(data)), args...)
		r := decodeEnvelope(t, out).Result
		if code != 0 || diag != "" || r == nil || r.Stats.Comparison.Untimed != r.Matched || !strings.Contains(out, `"count_change_pct": null`) || !strings.Contains(out, `"rate_change_pct": null`) || !strings.Contains(out, `"groups": []`) {
			t.Fatal(out, diag)
		}
	}
	out, diag, code := runCLIStdin(bytes.NewReader([]byte("{\"time\":\"2026-07-27T00:00:00Z\",\"s\":\"secret\",\"msg\":\"secret\"}\n{")), args...)
	if code != 3 || diag == "" || strings.Contains(out+diag, "secret") || decodeEnvelope(t, out).Result != nil {
		t.Fatal(out, diag)
	}
	out, diag, code = runCLIStdin(bytes.NewReader(nil), "--json", "--stats", "-")
	if code != 0 || diag != "" || strings.Contains(out, "comparison") {
		t.Fatal(out, diag)
	}
}

func TestCompareFailuresBeforeInput(t *testing.T) {
	const first = "--stats --compare-window 2026-07-26/2026-07-27"
	const pair = "--stats " + compareFlags
	for code, cases := range map[int][]string{
		2: {compareFlags, first, pair + " --compare-window 2026-07-28/2026-07-29", pair + " --since=2026-07-26", pair + " --until=2026-07-26", pair + " --bucket 5m", pair + " --input-format jsonl --group-by s --top 1", pair + " -f", "--stats --compare-window"},
		3: {first + " --compare-window=", first + " --compare-window secret/2026-07-28", first + " --compare-window 2026-07-26T23:59:59Z/2026-07-28", first + " --compare-window 2026-07-23/2026-07-24", first + " --compare-window 2026-07-28/2026-07-28", first + " --compare-window 2026-07-28/2026-07-27"},
	} {
		for _, raw := range cases {
			reader := new(countingReader)
			args := append([]string{"--json", "-"}, strings.Fields(raw)...)
			out, diag, got := runCLIWith(time.Time{}, fakeFollowClock(time.Unix(1, 0)), reader, args...)
			if got != code || reader.reads != 0 || diag == "" || decodeEnvelope(t, out).Result != nil || strings.Contains(out+diag, "secret") {
				t.Fatalf("%v: %d %s %s", args, got, out, diag)
			}
		}
	}
}

func TestCompareTypedGroupsAndFieldFilter(t *testing.T) {
	const input = `{"time":"2026-07-26T00:00:00Z","k":null,"ok":true,"msg":"a"}
{"time":"2026-07-27T00:00:00Z","ok":true,"msg":"b"}
{"time":"2026-07-27T00:00:00Z","k":"","ok":true,"msg":"c"}
{"time":"2026-07-26T00:00:00Z","k":["secret"],"ok":true,"msg":"d"}
{"time":"2026-07-27T00:00:00Z","k":[1],"ok":true,"msg":"e"}
{"time":"2026-07-26T00:00:00Z","k":{"secret":true},"ok":true,"msg":"f"}
{"time":"2026-07-27T00:00:00Z","k":true,"ok":true,"msg":"g"}
{"time":"2026-07-27T00:00:00Z","k":null,"ok":false,"msg":"h"}`
	args := strings.Fields("--stats " + compareFlags + " --input-format jsonl --field ok=true --group-by k --json -")
	out, diag, code := runCLIStdin(bytes.NewReader([]byte(input)), args...)
	r := decodeEnvelope(t, out).Result
	if code != 0 || diag != "" || r == nil || r.Matched != 7 || strings.Contains(out, "secret") {
		t.Fatal(out, diag)
	}
	f := r.Stats.Comparison.ByField
	want := map[string]string{"array": "retained", "missing": "added", "string": "added", "boolean": "added", "null": "removed", "object": "removed"}
	if f.Added != 3 || f.Removed != 2 || len(f.Groups) != len(want) {
		t.Fatal(out)
	}
	for _, g := range f.Groups {
		if g.Status != want[g.Type] {
			t.Fatal(out)
		}
		delete(want, g.Type)
		switch g.Type {
		case "boolean":
			if g.Value == nil || *g.Value != "true" {
				t.Fatal(out)
			}
		case "string":
			if g.Value == nil || *g.Value != "" {
				t.Fatal(out)
			}
		default:
			if g.Value != nil {
				t.Fatal(out)
			}
		}
	}
}
