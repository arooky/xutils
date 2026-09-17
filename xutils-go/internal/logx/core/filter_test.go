package core

import (
	"testing"
	"time"
)

func TestApplyLevelErrorKeepsContinuation(t *testing.T) {
	ev := Extract(sampleLog)
	f, err := ParseFilter("error", "", "")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 2 {
		t.Fatalf("matched=%d %+v", len(got), got)
	}
	if got[0].Level != LevelError || got[1].Line != 4 {
		t.Fatalf("%+v", got)
	}
}

func TestApplyTimeWindow(t *testing.T) {
	ev := Extract(sampleLog)
	f, err := ParseFilter("", "2026-07-27T17:20:00+08:00", "2026-07-27T17:40:00+08:00")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 4 {
		t.Fatalf("matched=%d %+v", len(got), got)
	}
}

func TestApplyDropsUnknownWhenLevelSet(t *testing.T) {
	ev := Extract("plain line\nINFO hello\n")
	f, err := ParseFilter("info", "", "")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 1 || got[0].Message != "hello" {
		t.Fatalf("%+v", got)
	}
}

func TestApplyDropsUntimedWhenWindowSet(t *testing.T) {
	ev := Extract("ERROR naked\n2026-07-27T17:00:00Z INFO timed\n")
	f, err := ParseFilter("", "2026-07-27T00:00:00Z", "2026-07-27T23:59:59Z")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 1 || got[0].Level != LevelInfo {
		t.Fatalf("%+v", got)
	}
}

func TestParseFilterInvertedWindow(t *testing.T) {
	_, err := ParseFilter("", "2026-07-28", "2026-07-27")
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("%v", err)
	}
}

func TestParseTimeLiteralDateOnlyUntilIsEndOfDay(t *testing.T) {
	t0, err := ParseTimeLiteral("2026-07-27", true)
	if err != nil {
		t.Fatal(err)
	}
	want := time.Date(2026, 7, 27, 23, 59, 59, 999999999, time.UTC)
	if !t0.Equal(want) {
		t.Fatalf("got %s", t0)
	}
	t1, err := ParseTimeLiteral("2026-07-27", false)
	if err != nil {
		t.Fatal(err)
	}
	wantStart := time.Date(2026, 7, 27, 0, 0, 0, 0, time.UTC)
	if !t1.Equal(wantStart) {
		t.Fatalf("since date=%s", t1)
	}
}

func TestParseFilterUnknownLevel(t *testing.T) {
	_, err := ParseFilter("loud", "", "")
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("%v", err)
	}
}
