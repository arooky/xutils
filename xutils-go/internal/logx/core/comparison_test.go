package core

import (
	"strconv"
	"strings"
	"testing"
)

func TestCompareBoundary(t *testing.T) {
	for _, value := range []string{"", "today", "-1h", "2026-02-29", "2026-01-01T00:00:00", "2026-01-01T0:00:00Z", "2026-01-01T00:00:00.0Z", "2026-01-01T00:00:00,5Z", "2026-01-01T00:00:00+24:00", "2026-01-01T00:00:00-01:60", "0000-01-01T00:00:00+00:01", "9999-12-31T23:59:59-00:01"} {
		if _, ok := parseBoundary(value); ok {
			t.Errorf("意外接受 %q", value)
		}
	}
	c, err := ParseComparison([]string{"0000-01-01/2000-01-01", "2000-01-01/2400-01-01"})
	if err != nil || c.Current.Seconds != 146097*86400 {
		t.Fatal(c, err)
	}
}

func TestCompareGlobalLimits(t *testing.T) {
	for _, bytesLimit := range []bool{true, false} {
		s := NewStats("s", nil)
		c, err := ParseComparison([]string{"2026-07-26/2026-07-27", "2026-07-27/2026-07-28"})
		if err != nil {
			t.Fatal(err)
		}
		s.Comparison = c
		n := maxGroups
		if bytesLimit {
			n = 1
		}
		for i := 0; i < n; i++ {
			value := strconv.Itoa(i)
			if bytesLimit {
				value = strings.Repeat("a", maxGroupBytes)
			}
			key := groupKey{kind: "string", value: value}
			for _, w := range []Window{c.Baseline, c.Current} {
				if addErr := s.Add(Event{HasTime: true, Instant: w.Start, group: &key}); addErr != nil {
					t.Fatal(addErr)
				}
			}
		}
		extra := groupKey{kind: "string", value: "extra"}
		if addErr := s.Add(Event{HasTime: true, Instant: c.Current.Start, group: &extra}); addErr == nil || addErr.Code != CodeInvalidInput {
			t.Fatal(addErr)
		}
		if len(c.counts) != n || c.Totals.CurrentCount != n {
			t.Fatal("超额组进入了比较表")
		}
		s.Finish()
		if len(c.ByField.Groups) != n || c.ByField.Added != 0 || c.ByField.Removed != 0 || c.counts != nil {
			t.Fatal("分组计数或回收异常")
		}
	}
}
