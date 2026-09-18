package core

import (
	"testing"
	"time"
)

func TestApplyLevelErrorKeepsContinuation(t *testing.T) {
	ev := Extract(sampleLog)
	f, err := ParseFilter("error", "", "", time.Time{})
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
	f, err := ParseFilter("", "2026-07-27T17:20:00+08:00", "2026-07-27T17:40:00+08:00", time.Time{})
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
	f, err := ParseFilter("info", "", "", time.Time{})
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
	f, err := ParseFilter("", "2026-07-27T00:00:00Z", "2026-07-27T23:59:59Z", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 1 || got[0].Level != LevelInfo {
		t.Fatalf("%+v", got)
	}
}

func TestParseFilterInvertedWindow(t *testing.T) {
	_, err := ParseFilter("", "2026-07-28", "2026-07-27", time.Time{})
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
	_, err := ParseFilter("loud", "", "", time.Time{})
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("%v", err)
	}
}

func TestParseRelativeSinceLooksBack(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	f, err := ParseFilter("", "10m", "", now)
	if err != nil {
		t.Fatal(err)
	}
	want := now.Add(-10 * time.Minute)
	if f.Since == nil || !f.Since.Equal(want) {
		t.Fatalf("since=%v want=%s", f.Since, want)
	}
}

func TestParseRelativeUntilLooksForward(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	f, err := ParseFilter("", "", "1h30m", now)
	if err != nil {
		t.Fatal(err)
	}
	want := now.Add(90 * time.Minute)
	if f.Until == nil || !f.Until.Equal(want) {
		t.Fatalf("until=%v want=%s", f.Until, want)
	}
}

func TestParseRelative500msBothSides(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 500000000, time.UTC)
	f, err := ParseFilter("", "500ms", "500ms", now)
	if err != nil {
		t.Fatal(err)
	}
	if f.Since == nil || !f.Since.Equal(now.Add(-500*time.Millisecond)) {
		t.Fatalf("since=%v", f.Since)
	}
	if f.Until == nil || !f.Until.Equal(now.Add(500*time.Millisecond)) {
		t.Fatalf("until=%v", f.Until)
	}
}

func TestApplyRelativeSince10mInjectedClock(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	body := now.Add(-time.Minute).Format(time.RFC3339Nano) + " INFO recent\n" +
		now.Add(-2*time.Hour).Format(time.RFC3339Nano) + " WARN too-old\n"
	ev := Extract(body)
	f, err := ParseFilter("", "10m", "", now)
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(ev, f)
	if len(got) != 1 || got[0].Message != "recent" {
		t.Fatalf("%+v", got)
	}
}

func TestParseRelativeInvalid(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	for _, s := range []string{"0s", "-10m", "10min", "10", "10 minutes"} {
		_, err := ParseFilter("", s, "", now)
		if err == nil || err.Code != CodeInvalidInput {
			t.Fatalf("%q: %v", s, err)
		}
	}
}

func TestParseRelativeMixedInverted(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	_, err := ParseFilter("", "10m", "2020-01-01", now)
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("%v", err)
	}
}

func TestParseAbsolutePreferredOverDuration(t *testing.T) {
	now := time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC)
	f, err := ParseFilter("", "2026-07-27T17:00:00Z", "", now)
	if err != nil {
		t.Fatal(err)
	}
	want := time.Date(2026, 7, 27, 17, 0, 0, 0, time.UTC)
	if f.Since == nil || !f.Since.Equal(want) {
		t.Fatalf("绝对语法被相对窗抢走：%v", f.Since)
	}
}
