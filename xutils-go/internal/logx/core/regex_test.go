package core

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func mustRegex(t *testing.T, raw string) Filter {
	t.Helper()
	f, err := WithRegex(Filter{}, raw, true)
	if err != nil {
		t.Fatal(err)
	}
	return f
}

func messages(evs []Event) []string {
	out := make([]string, 0, len(evs))
	for _, ev := range evs {
		out = append(out, ev.Message)
	}
	return out
}

func TestWithRegexUnsetEmptyInvalidAndRaw(t *testing.T) {
	base, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	kept, err := WithRegex(base, "", false)
	if err != nil || kept.HasRegex() || kept.Regex != "" || !kept.HasLevel {
		t.Fatalf("未传 flag 不得改过滤器：%+v %v", kept, err)
	}
	if kept.RegexJSON() != nil {
		t.Fatal("未传 flag 时 RegexJSON 应为 nil")
	}
	if _, err := WithRegex(base, "", true); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("显式空串应为 invalid_input，得到 %v", err)
	}
	for _, bad := range []string{"(", "[a-", "a**", `\8`, "(?<!x)y", `(a)\1`} {
		if _, err := WithRegex(base, bad, true); err == nil || err.Code != CodeInvalidInput {
			t.Fatalf("%q 应为 invalid_input，得到 %v", bad, err)
		} else if !strings.Contains(err.Message, "--regex") {
			t.Fatalf("错误信息应指明 --regex：%q", err.Message)
		}
	}
	ws, err := WithRegex(base, " x ", true)
	if err != nil || !ws.HasRegex() || ws.Regex != " x " || !ws.HasLevel {
		t.Fatalf("模式不得 Trim 且保留级别：%+v %v", ws, err)
	}
	if j := ws.RegexJSON(); j == nil || *j != " x " {
		t.Fatalf("RegexJSON 应回显原始模式：%v", j)
	}
}

func TestApplyRegexAnchorsAlternationUnicodeAndFlags(t *testing.T) {
	body := "" +
		"2026-01-02T00:00:00Z INFO connection refused\n" +
		"2026-01-02T00:00:01Z INFO connection reset by peer\n" +
		"2026-01-02T00:00:02Z INFO retry connection refused\n" +
		"2026-01-02T00:00:03Z INFO Connection Refused\n" +
		"2026-01-02T00:00:04Z INFO 完成 42\n" +
		"2026-01-02T00:00:05Z INFO done\n"
	ev := Extract(body)

	cases := []struct {
		pattern string
		want    []string
	}{
		{"^connection (refused|reset)", []string{"connection refused", "connection reset by peer"}},
		{"refused$", []string{"connection refused", "retry connection refused"}},
		{"^connection refused$", []string{"connection refused"}},
		{"refused|done", []string{"connection refused", "retry connection refused", "done"}},
		{"(?i)^connection refused$", []string{"connection refused", "Connection Refused"}},
		{`^\p{Han}+ \d+$`, []string{"完成 42"}},
		{"^完成", []string{"完成 42"}},
		{"^.. 42$", []string{"完成 42"}},
		{"nothing-here", []string{}},
	}
	for _, c := range cases {
		got := messages(Apply(ev, mustRegex(t, c.pattern)))
		if strings.Join(got, "|") != strings.Join(c.want, "|") {
			t.Errorf("%q：得到 %q，期望 %q", c.pattern, got, c.want)
		}
	}
	if got := Apply(ev, mustRegex(t, "Connection")); len(got) != 1 || got[0].Message != "Connection Refused" {
		t.Fatalf("默认区分大小写：%+v", got)
	}
}

func TestApplyRegexUsesMessageNotRawTimestampLevelOrPath(t *testing.T) {
	ev := Extract("2026-01-02T00:00:00Z [ERROR] plain\n")
	if len(ev) != 1 || ev[0].Message != "plain" {
		t.Fatalf("夹具：%+v", ev)
	}
	ev[0].Path = "/var/log/needle.log"
	for _, p := range []string{"ERROR", "error", `^2026`, `\[`, "needle", `^2026-01-02T00:00:00Z \[ERROR\] plain$`} {
		if len(Apply(ev, mustRegex(t, p))) != 0 {
			t.Fatalf("%q 只出现在 Raw/时间戳/级别/路径，不得命中", p)
		}
	}
	if len(Apply(ev, mustRegex(t, "^plain$"))) != 1 {
		t.Fatal("锚点应作用于已剥离的 message")
	}
}

func TestApplyRegexNoTrimAndWhitespace(t *testing.T) {
	evs := []Event{{Message: "  x"}, {Message: "x"}}
	if got := messages(Apply(evs, mustRegex(t, "^  x$"))); len(got) != 1 || got[0] != "  x" {
		t.Fatalf("首部空白应参与匹配：%q", got)
	}
	if got := Apply(evs, mustRegex(t, "x ")); len(got) != 0 {
		t.Fatalf("尾部空白不得被 Trim：%+v", got)
	}
}

func TestApplyRegexContinuationInheritsWhenParentMisses(t *testing.T) {
	body := "2026-01-02T00:00:00Z ERROR parent-miss\n    at Worker.Run line 42\n"
	all := Extract(body)
	if len(all) != 2 || all[1].Level != LevelError || !all[1].HasTime {
		t.Fatalf("续行应先继承：%+v", all)
	}
	got := Apply(all, mustRegex(t, `^\s+at \w+\.\w+ line \d+$`))
	if len(got) != 1 {
		t.Fatalf("不得自动附带父行：%+v", got)
	}
	if got[0].Level != LevelError || got[0].Timestamp == nil || *got[0].Timestamp != *all[0].Timestamp {
		t.Fatalf("父行未命中不得破坏继承：%+v", got[0])
	}
	if len(Apply(all, mustRegex(t, "parent-miss\n"))) != 0 {
		t.Fatal("不得把相邻事件拼接后匹配")
	}
	if len(Apply(all, mustRegex(t, `(?s)parent-miss.*Worker`))) != 0 {
		t.Fatal("(?s) 也不得跨事件")
	}
}

func TestApplyRegexAndContainsAndLevel(t *testing.T) {
	body := "" +
		"2026-01-02T00:00:00Z INFO conn-a refused\n" +
		"2026-01-02T00:00:01Z ERROR conn-b refused\n" +
		"2026-01-02T00:00:02Z ERROR conn-c reset\n" +
		"2026-01-02T00:00:03Z ERROR other refused\n"
	f, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	f, err = WithContains(f, "refused", true)
	if err != nil {
		t.Fatal(err)
	}
	f, err = WithRegex(f, `^conn-\w`, true)
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(Extract(body), f)
	if len(got) != 1 || got[0].Message != "conn-b refused" {
		t.Fatalf("级别、contains、regex 应取 AND：%+v", got)
	}
}

func TestExtractorChunkAndFlushThenRegex(t *testing.T) {
	var x Extractor
	partial, err := x.Push("2026-01-02T00:00:00Z INFO conn")
	if err != nil || len(partial) != 0 {
		t.Fatalf("跨块未成行不得提前产出：%v %+v", err, partial)
	}
	done, err := x.Push("ection 跨块\r\n")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(done, mustRegex(t, `^connection \p{Han}+$`))
	if len(got) != 1 || got[0].Message != "connection 跨块" {
		t.Fatalf("跨块完成后应按 message 匹配：%+v", got)
	}

	var y Extractor
	if _, err := y.Push("2026-01-02T00:00:01Z INFO flush-tail"); err != nil {
		t.Fatal(err)
	}
	tail, err := y.Flush()
	if err != nil {
		t.Fatal(err)
	}
	if got := Apply(tail, mustRegex(t, "^flush-tail$")); len(got) != 1 {
		t.Fatalf("Flush 未完成行仍过滤 message：%+v", got)
	}
}

func TestScanRegexMultiFileStdinZeroAndEmpty(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-01-02T00:00:02Z INFO err-2\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("2026-01-02T00:00:01Z INFO err-1\n2026-01-02T00:00:03Z INFO ok\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	f := mustRegex(t, `^err-\d$`)
	got := Scan([]string{a, b}, nil, f)
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if got.Report.Scanned != 3 || got.Report.Matched != 2 {
		t.Fatalf("scanned 含未命中：%+v", got.Report)
	}
	if m := messages(got.Report.Events); strings.Join(m, ",") != "err-1,err-2" {
		t.Fatalf("多文件仍按时间戳合并：%q", m)
	}
	if got.Report.Regex == nil || *got.Report.Regex != `^err-\d$` {
		t.Fatalf("regex=%v", got.Report.Regex)
	}

	dirGot := Scan([]string{dir}, nil, f)
	if dirGot.ExitCode != ExitOK || dirGot.Report == nil || dirGot.Report.Matched != 2 || dirGot.Report.Regex == nil {
		t.Fatalf("目录递归：%+v", dirGot)
	}

	in := bytes.NewReader([]byte("2026-01-02T00:00:00Z INFO err-9\n2026-01-02T00:00:01Z INFO other\n"))
	stdinGot := Scan([]string{"-"}, in, f)
	if stdinGot.ExitCode != ExitOK || stdinGot.Report == nil || stdinGot.Report.Matched != 1 || stdinGot.Report.Path != "-" {
		t.Fatalf("stdin：%+v", stdinGot)
	}

	zero := Scan([]string{a}, nil, mustRegex(t, "^nomatch$"))
	if zero.ExitCode != ExitOK || zero.Report == nil || zero.Report.Scanned != 1 || zero.Report.Matched != 0 || len(zero.Report.Events) != 0 {
		t.Fatalf("0 命中仍成功：%+v", zero)
	}
	if zero.Report.Regex == nil || *zero.Report.Regex != "^nomatch$" {
		t.Fatalf("空结果仍带 regex：%v", zero.Report.Regex)
	}

	plain := Scan([]string{a}, nil, Filter{})
	if plain.Report == nil || plain.Report.Regex != nil || plain.Report.Matched != 1 {
		t.Fatalf("未传 regex 字段应省略且行为不变：%+v", plain.Report)
	}

	emptyDir := filepath.Join(t.TempDir(), "empty")
	if err := os.Mkdir(emptyDir, 0o755); err != nil {
		t.Fatal(err)
	}
	empty := Scan([]string{emptyDir}, nil, f)
	if empty.ExitCode != ExitOK || empty.Report == nil || empty.Report.Scanned != 0 || empty.Report.Regex == nil {
		t.Fatalf("空目录报告应带 regex：%+v", empty)
	}
}

func TestFollowRegexInitialAppendAndRotate(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	initial := "2026-01-02T00:00:00Z INFO keep-1\n2026-01-02T00:00:01Z INFO drop-1\n"
	if err := os.WriteFile(p, []byte(initial), 0o644); err != nil {
		t.Fatal(err)
	}
	f := mustRegex(t, `^keep-\d$`)
	got := ScanFollow([]string{p}, nil, f, boundedFollow(30*time.Millisecond, func() {
		fh, err := os.OpenFile(p, os.O_APPEND|os.O_WRONLY, 0)
		if err != nil {
			t.Errorf("追加：%v", err)
			return
		}
		_, _ = fh.WriteString("2026-01-02T00:00:02Z INFO keep-2\n2026-01-02T00:00:03Z INFO keep-22\n")
		_ = fh.Close()
	}))
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if got.Report.Scanned != 4 || got.Report.Matched != 2 {
		t.Fatalf("追加后 scanned/matched：%+v", got.Report)
	}
	if m := messages(got.Report.Events); strings.Join(m, ",") != "keep-1,keep-2" {
		t.Fatalf("初始命中在前，追加不重排：%q", m)
	}
	if got.Report.Regex == nil || *got.Report.Regex != `^keep-\d$` {
		t.Fatalf("follow 报告应带 regex：%v", got.Report.Regex)
	}

	rot := filepath.Join(dir, "rot.log")
	const (
		oldBody = "2026-01-02T00:00:00Z INFO hit-old\nDANGLING hit-"
		newBody = "2026-01-02T00:00:01Z INFO hit-new\n2026-01-02T00:00:02Z INFO other\n"
	)
	if err := os.WriteFile(rot, []byte(oldBody), 0o644); err != nil {
		t.Fatal(err)
	}
	rotated := ScanFollow([]string{rot}, nil, mustRegex(t, "hit-"), boundedFollow(30*time.Millisecond, func() {
		replacePathWithNewFile(t, rot, newBody)
	}))
	if rotated.ExitCode != ExitOK || rotated.Report == nil {
		t.Fatalf("%+v", rotated)
	}
	if rotated.Report.Scanned != 3 || rotated.Report.Matched != 2 {
		t.Fatalf("轮转 scanned 应含新文件未命中、不含被丢弃片段：%+v", rotated.Report)
	}
	m := messages(rotated.Report.Events)
	if strings.Join(m, ",") != "hit-old,hit-new" {
		t.Fatalf("轮转过滤：%q", m)
	}
	for _, ev := range rotated.Report.Events {
		if strings.Contains(ev.Raw, "DANGLING") {
			t.Fatalf("旧文件未完成片段不得进入：%+v", ev)
		}
	}
}

func TestFollowRegexStdinChunksAndEmptyDir(t *testing.T) {
	in := &chunkReader{parts: [][]byte{
		[]byte("\xEF\xBB\xBF2026-01-02T00:00:00Z INFO conn"),
		[]byte("ection \xE5\xAE"),
		[]byte("\x8C\xE6\x88\x90\r"),
		[]byte("\n2026-01-02T00:00:01Z INFO other\n"),
	}}
	got := ScanFollow([]string{"-"}, in, mustRegex(t, `^connection \p{Han}{2}$`), boundedFollow(30*time.Millisecond, nil))
	if got.ExitCode != ExitOK || got.Report == nil || got.Report.Scanned != 2 || got.Report.Matched != 1 {
		t.Fatalf("stdin 跨块（BOM/半个 UTF-8/CRLF）：%+v", got)
	}
	if got.Report.Events[0].Message != "connection 完成" || got.Report.Regex == nil {
		t.Fatalf("%+v", got.Report)
	}

	dir := t.TempDir()
	empty := ScanFollow([]string{dir}, nil, mustRegex(t, "x"), boundedFollow(20*time.Millisecond, nil))
	if empty.ExitCode != ExitOK || empty.Report == nil || empty.Report.Scanned != 0 {
		t.Fatalf("%+v", empty)
	}
	if empty.Report.Regex == nil || *empty.Report.Regex != "x" || len(empty.Report.Events) != 0 {
		t.Fatalf("空目录 follow 应带 regex：%+v", empty.Report)
	}
}
