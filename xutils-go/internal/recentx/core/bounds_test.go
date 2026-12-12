package core

import (
	"testing"
	"time"
	_ "time/tzdata"
)

func TestCivilTime(t *testing.T) {
	zone, e := time.LoadLocation("America/New_York")
	if e != nil {
		t.Fatal(e)
	}
	for _, c := range []struct {
		date, bad string
		hours     int
	}{{"2026-03-08", "02:30", 23}, {"2026-11-01", "01:30:01", 25}} {
		now, e := time.ParseInLocation(time.DateOnly, c.date, zone)
		if e != nil {
			t.Fatal(e)
		}
		b, err := ParseBounds(c.date, c.date, true, true, now)
		if err != nil || b.Until.Sub(*b.Since) != time.Duration(c.hours)*time.Hour {
			t.Fatalf("%s: %+v %v", c.date, b, err)
		}
		if _, err := ParseBounds(c.bad, "", true, false, now); err == nil {
			t.Fatal(c.bad)
		}
		b, err = ParseBounds("09:00", "12:00:25", true, true, now)
		if err != nil || b.Since.Format(time.DateTime) != c.date+" 09:00:00" || b.Until.Format(time.DateTime) != c.date+" 12:00:25" {
			t.Fatalf("%+v %v", b, err)
		}
	}
	apia, e := time.LoadLocation("Pacific/Apia")
	if e != nil {
		t.Fatal(e)
	}
	if _, err := ParseBounds("", "2011-12-30", false, true, time.Now().In(apia)); err == nil {
		t.Fatal("跳过的日期")
	}
}

func TestIntervalIntersectionBeforeRanking(t *testing.T) {
	now := time.Date(2026, 11, 1, 6, 30, 0, 0, time.UTC)
	b, e := ParseBounds("2026-11-01T01:30:00.000000001-04:00", "2026-11-01T01:30:00-05:00", true, true, now)
	if e != nil || !b.Until.Equal(now) || !b.contains(*b.Since) || b.contains(b.Since.Add(-1)) || b.contains(now) || !b.contains(now.Add(-1)) {
		t.Fatalf("%+v %v", b, e)
	}
	for _, field := range []string{TimeAtime, TimeCtime} {
		rank := newRecentRank(now, 15*time.Minute, 2, field)
		rank.bounds = b
		for i, age := range []time.Duration{0, 20 * time.Minute, 15 * time.Minute, 10 * time.Minute, 5 * time.Minute} {
			f := FileEntry{Path: string(rune('a' + i)), Mtime: now, Atime: now.Add(-age), Ctime: now.Add(-age)}
			rank.add(f)
			if i == 1 && rank.Len() != 0 {
				t.Fatal("交集外的文件进入前 K 项")
			}
		}
		if got := rank.finish(); len(got) != 2 || got[0].Path != "e" || got[1].Path != "d" {
			t.Fatal(got)
		}
	}
}
