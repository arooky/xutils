package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/logx/core"
)

func TestFormatResultTimelineAndQuiet(t *testing.T) {
	ts := "2026-07-27T17:10:00+08:00"
	rep := &core.LogReport{
		Events: []core.Event{
			{Timestamp: &ts, Level: core.LevelInfo, Message: "started"},
			{Timestamp: nil, Level: core.LevelUnknown, Message: "plain"},
		},
	}
	s := FormatResult(rep, false)
	if !strings.Contains(s, ts+"\tinfo\tstarted") {
		t.Fatalf("%q", s)
	}
	if !strings.Contains(s, "-\t-\tplain") {
		t.Fatalf("未知时间/级别应为 -：%q", s)
	}
	q := FormatResult(rep, true)
	if q != "started\nplain" {
		t.Fatalf("quiet=%q", q)
	}

	multi := &core.LogReport{
		Paths: []string{"a.log", "b.log"},
		Events: []core.Event{
			{Path: "a.log", Timestamp: &ts, Level: core.LevelInfo, Message: "started"},
			{Path: "b.log", Timestamp: nil, Level: core.LevelUnknown, Message: "plain"},
		},
	}
	m := FormatResult(multi, false)
	if !strings.Contains(m, "a.log\t"+ts+"\tinfo\tstarted") {
		t.Fatalf("多文件人类轨应带 path：%q", m)
	}

	fromDir := &core.LogReport{
		Paths: []string{"logs"},
		Events: []core.Event{
			{Path: "logs/a.log", Timestamp: &ts, Level: core.LevelInfo, Message: "started"},
			{Path: "logs/b.log", Timestamp: nil, Level: core.LevelUnknown, Message: "plain"},
		},
	}
	d := FormatResult(fromDir, false)
	if !strings.Contains(d, "logs/a.log\t") {
		t.Fatalf("单目录展开多文件应带 path：%q", d)
	}
}

func TestColorizeNoColorPreservesText(t *testing.T) {
	if Colorize("x", KindFatal, false) != "x" {
		t.Fatal("无色不得丢信息")
	}
	if !strings.Contains(Colorize("x", KindFatal, true), "x") {
		t.Fatal("着色不得丢信息")
	}
}

func TestFormatSummaryAndFilter(t *testing.T) {
	lvl := "error"
	rep := &core.LogReport{Path: "app.log", Paths: []string{"app.log"}, Scanned: 6, Matched: 2, Level: &lvl}
	if got := FormatSummary(rep); !strings.Contains(got, "scanned=6") || !strings.Contains(got, "matched=2") || !strings.Contains(got, "paths=app.log") {
		t.Fatalf("%q", got)
	}
	if got := FormatFilter(rep); !strings.Contains(got, "level=error") || strings.Contains(got, "contains=") {
		t.Fatalf("未传 contains 时 -vv 行保持原样：%q", got)
	}
	needle := "connection refused"
	rep.Contains = &needle
	if got := FormatFilter(rep); !strings.Contains(got, "contains=connection refused") || strings.Contains(got, "regex=") {
		t.Fatalf("%q", got)
	}
	pattern := "^connection (refused|reset)"
	rep.Regex = &pattern
	if got := FormatFilter(rep); !strings.HasSuffix(got, "contains=connection refused regex=^connection (refused|reset)") {
		t.Fatalf("%q", got)
	}
}

func TestWriteJSONLineIsCompactEnvelope(t *testing.T) {
	var buf strings.Builder
	rep := StreamEventReport(
		[]string{"app.log"},
		core.Filter{},
		core.Event{Path: "app.log", Line: 1, Level: core.LevelInfo, Message: "started", Raw: "INFO started"},
		1,
		1,
		nil,
	)
	if err := WriteJSONLine(&buf, rep, true, nil); err != nil {
		t.Fatal(err)
	}
	s := buf.String()
	if strings.Count(s, "\n") != 1 || strings.Contains(s, "\n  ") {
		t.Fatalf("JSONL 必须一行 compact：%q", s)
	}
	if !strings.Contains(s, `"matched":1`) || !strings.Contains(s, `"message":"started"`) {
		t.Fatalf("%s", s)
	}
	if strings.Contains(s, `"contains"`) || strings.Contains(s, `"regex"`) {
		t.Fatalf("未传 contains/regex 时 JSONL 不得出现该字段：%s", s)
	}

	var with strings.Builder
	f, err := core.WithContains(core.Filter{}, "started", true)
	if err != nil {
		t.Fatal(err)
	}
	f, err = core.WithRegex(f, "^start", true)
	if err != nil {
		t.Fatal(err)
	}
	rep = StreamEventReport(
		[]string{"app.log"},
		f,
		core.Event{Path: "app.log", Line: 1, Level: core.LevelInfo, Message: "started", Raw: "INFO started"},
		1,
		1,
		nil,
	)
	if err := WriteJSONLine(&with, rep, true, nil); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(with.String(), `"contains":"started","regex":"^start","exclude":null`) {
		t.Fatalf("JSONL 应带 contains 与 regex：%s", with.String())
	}
}
