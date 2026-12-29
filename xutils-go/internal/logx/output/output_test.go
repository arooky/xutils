package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/logx/core"
)

func TestTerminalOnlyEscapesInputFields(t *testing.T) {
	msg := "中文\x1b[31m\r\t\u009b\u202e"
	ev := core.Event{Path: "a\tb\nc", Message: msg, Role: core.RoleMatch}
	want := "中文\\x1b[31m\\r\\t\\u009b\\u202e"
	if got := FormatEvent(ev, true, true, true); got != want {
		t.Fatalf("终端精简消息 %q", got)
	}
	if got := FormatEvent(ev, true, false, true); got != "a\\tb\\nc\t"+core.RoleMatch+"\t-\t-\t"+want {
		t.Fatalf("终端字段与分列 %q", got)
	}
	if got := FormatEvent(ev, false, true, false); got != msg {
		t.Fatalf("重定向改动了消息 %q", got)
	}
	ev.Structured = true
	if got := FormatEvent(ev, false, true, true); got != want {
		t.Fatalf("JSONL 消息重复转义 %q", got)
	}
}

func TestFormatResultTimelineAndQuiet(t *testing.T) {
	ts := "2026-07-27T17:10:00+08:00"
	rep := &core.LogReport{
		Events: []core.Event{
			{Timestamp: &ts, Level: core.LevelInfo, Message: "started"},
			{Timestamp: nil, Level: core.LevelUnknown, Message: "plain"},
		},
	}
	s := FormatResult(rep, false, false)
	if !strings.Contains(s, ts+"\tinfo\tstarted") {
		t.Fatalf("%q", s)
	}
	if !strings.Contains(s, "-\t-\tplain") {
		t.Fatalf("未知时间/级别应为 -：%q", s)
	}
	q := FormatResult(rep, true, false)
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
	m := FormatResult(multi, false, false)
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
	d := FormatResult(fromDir, false, false)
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
	got := FormatFilter(rep)
	if !strings.HasSuffix(got, "contains=connection refused regex=^connection (refused|reset)") {
		t.Fatalf("%q", got)
	}
	if strings.Contains(got, "before_context=") || strings.Contains(got, "after_context=") {
		t.Fatalf("未传上下文时 -vv 不得出现窗口：%q", got)
	}
	zero := 0
	one := 1
	rep.AfterContext = &zero
	rep.BeforeContext = &one
	got = FormatFilter(rep)
	if !strings.Contains(got, "before_context=1") || !strings.Contains(got, "after_context=0") {
		t.Fatalf("显式 0 应回显：%q", got)
	}
}

func TestFormatEventContextRoleColumn(t *testing.T) {
	ts := "2026-07-27T17:10:00+08:00"
	ev := core.Event{Path: "a.log", Timestamp: &ts, Level: core.LevelError, Message: "hit", Role: core.RoleMatch}
	if got := FormatEvent(ev, false, false, false); got != core.RoleMatch+"\t"+ts+"\terror\thit" {
		t.Fatalf("单文件角色列：%q", got)
	}
	if got := FormatEvent(ev, true, false, false); got != "a.log\t"+core.RoleMatch+"\t"+ts+"\terror\thit" {
		t.Fatalf("多文件角色列：%q", got)
	}
	if got := FormatEvent(ev, true, true, false); got != "hit" {
		t.Fatalf("quiet 仍只输出 message：%q", got)
	}
	plain := ev
	plain.Role = ""
	if got := FormatEvent(plain, false, false, false); got != ts+"\terror\thit" {
		t.Fatalf("未启用上下文时不得多一列：%q", got)
	}
}

func TestWriteJSONLineIsCompactEnvelope(t *testing.T) {
	var buf strings.Builder
	rep := StreamEventReport(
		[]string{"app.log"},
		core.Filter{},
		core.Context{},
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
	if strings.Contains(s, `"contains"`) || strings.Contains(s, `"regex"`) || strings.Contains(s, `"role"`) || strings.Contains(s, `before_context`) || strings.Contains(s, `after_context`) {
		t.Fatalf("未传 contains/regex/上下文时 JSONL 不得出现这些字段：%s", s)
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
		core.Context{},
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

	var ctxLine strings.Builder
	one, zero := 1, 0
	ev := core.Event{Path: "app.log", Line: 2, Level: core.LevelInfo, Message: "near", Raw: "INFO near", Role: core.RoleContext}
	rep = StreamEventReport([]string{"app.log"}, core.Filter{}, core.Context{Before: &one, After: &zero}, ev, 2, 0, nil)
	if err := WriteJSONLine(&ctxLine, rep, true, nil); err != nil {
		t.Fatal(err)
	}
	cs := ctxLine.String()
	if !strings.Contains(cs, `"before_context":1,"after_context":0`) || !strings.Contains(cs, `"role":"context"`) || !strings.Contains(cs, `"matched":0`) {
		t.Fatalf("流式上下文 JSONL 应回显窗口并带 role：%s", cs)
	}
}
