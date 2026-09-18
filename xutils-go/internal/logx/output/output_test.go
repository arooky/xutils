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
	if got := FormatFilter(rep); !strings.Contains(got, "level=error") {
		t.Fatalf("%q", got)
	}
}
