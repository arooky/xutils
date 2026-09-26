package core

import (
	"fmt"
	"math"
	"strings"
	"testing"
	"time"
)

func TestParseRoot(t *testing.T) {
	got, err := ParseRoot(nil)
	if err != nil || got != "." {
		t.Fatalf("默认 .：%q %v", got, err)
	}
	got, err = ParseRoot([]string{"a"})
	if err != nil || got != "a" {
		t.Fatalf("单路径：%q %v", got, err)
	}
	_, err = ParseRoot([]string{""})
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空路径应 invalid_input：%v", err)
	}
	_, err = ParseRoot([]string{"  "})
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空白路径应 invalid_input：%v", err)
	}
}

func TestParseWithin(t *testing.T) {
	cases := []struct {
		in   string
		want time.Duration
	}{
		{"30s", 30 * time.Second},
		{"5m", 5 * time.Minute},
		{"2h", 2 * time.Hour},
		{"7d", 7 * 24 * time.Hour},
		{"1H", time.Hour},
		{" 24h ", 24 * time.Hour},
	}
	for _, c := range cases {
		got, err := ParseWithin(c.in)
		if err != nil || got != c.want {
			t.Errorf("ParseWithin(%q)=%v %v want %v", c.in, got, err, c.want)
		}
	}

	bads := []string{"", "  ", "1", "0h", "-1h", "1h30m", "1x", "ms", "1.5h", "9223372036854775807s"}
	for _, in := range bads {
		_, err := ParseWithin(in)
		if err == nil || err.Code != CodeInvalidWithin {
			t.Errorf("ParseWithin(%q) 应 invalid_within，得到 %v", in, err)
		}
	}
}

func TestParseWithinNoOverflow(t *testing.T) {
	units := []struct {
		suffix string
		unit   time.Duration
	}{
		{"s", time.Second},
		{"m", time.Minute},
		{"h", time.Hour},
		{"d", 24 * time.Hour},
	}
	for _, u := range units {
		maxN := int64(math.MaxInt64) / int64(u.unit)
		got, err := ParseWithin(fmt.Sprintf("%d%s", maxN, u.suffix))
		want := time.Duration(maxN) * u.unit
		if err != nil || got != want || got <= 0 {
			t.Fatalf("上限 %d%s：got=%v err=%v want=%v", maxN, u.suffix, got, err, want)
		}
		_, err = ParseWithin(fmt.Sprintf("%d%s", maxN+1, u.suffix))
		if err == nil || err.Code != CodeInvalidWithin {
			t.Fatalf("溢出 %d%s 应 invalid_within，得到 %v", maxN+1, u.suffix, err)
		}
	}
}

func TestParseTop(t *testing.T) {
	if err := ParseTop(1); err != nil {
		t.Fatal(err)
	}
	if err := ParseTop(MaxTop); err != nil {
		t.Fatal(err)
	}
	for _, n := range []int{0, -1, MaxTop + 1} {
		if err := ParseTop(n); err == nil || err.Code != CodeInvalidTop {
			t.Errorf("ParseTop(%d) 应 invalid_top，得到 %v", n, err)
		}
	}
}

func TestParseMaxDepth(t *testing.T) {
	if err := ParseMaxDepth(0); err != nil {
		t.Fatal(err)
	}
	if err := ParseMaxDepth(1); err != nil {
		t.Fatal(err)
	}
	if err := ParseMaxDepth(-1); err == nil || err.Code != CodeInvalidMaxDepth {
		t.Fatalf("负值应 invalid_max_depth，得到 %v", err)
	}
}

func TestSelectRecent(t *testing.T) {
	now := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	a := FileEntry{Path: "a.txt", Mtime: now.Add(-time.Second)}
	b := FileEntry{Path: "b.txt", Mtime: now.Add(-3 * time.Second)}
	c := FileEntry{Path: "c.txt", Mtime: now.Add(-10 * time.Second)}
	tie1 := FileEntry{Path: "z.txt", Mtime: now.Add(-2 * time.Second)}
	tie2 := FileEntry{Path: "m.txt", Mtime: now.Add(-2 * time.Second)}

	got := SelectRecent([]FileEntry{c, a, b}, now, 0, 0, TimeMtime)
	if len(got) != 3 || got[0].Path != "a.txt" || got[1].Path != "b.txt" || got[2].Path != "c.txt" {
		t.Fatalf("全量降序：%+v", got)
	}

	got = SelectRecent([]FileEntry{c, a, b}, now, 4*time.Second, 0, TimeMtime)
	if len(got) != 2 || got[0].Path != "a.txt" || got[1].Path != "b.txt" {
		t.Fatalf("within 丢掉过旧：%+v", got)
	}

	got = SelectRecent([]FileEntry{c, a, b}, now, 0, 1, TimeMtime)
	if len(got) != 1 || got[0].Path != "a.txt" {
		t.Fatalf("top 截最新：%+v", got)
	}

	got = SelectRecent([]FileEntry{tie1, tie2}, now, 0, 0, TimeMtime)
	if len(got) != 2 || got[0].Path != "m.txt" || got[1].Path != "z.txt" {
		t.Fatalf("mtime 相同按路径：%+v", got)
	}

	future := FileEntry{Path: "future.txt", Mtime: now.Add(time.Second)}
	got = SelectRecent([]FileEntry{future, c}, now, time.Second, 0, TimeMtime)
	if len(got) != 1 || got[0].Path != "future.txt" {
		t.Fatalf("未来 mtime 应保留：%+v", got)
	}

	within := 4 * time.Second
	edge := FileEntry{Path: "edge.txt", Mtime: now.Add(-within)}
	justOld := FileEntry{Path: "just-old.txt", Mtime: now.Add(-within - time.Nanosecond)}
	got = SelectRecent([]FileEntry{justOld, edge, future}, now, within, 0, TimeMtime)
	if len(got) != 2 || got[0].Path != "future.txt" || got[1].Path != "edge.txt" {
		t.Fatalf("应含精确边界与未来，丢掉边界外 1ns：%+v", got)
	}

	// 'B' (0x42) 按字节序先于 'a' (0x61)；不是大小写折叠。
	same := now.Add(-time.Second)
	got = SelectRecent([]FileEntry{
		{Path: "a.txt", Mtime: same},
		{Path: "B.txt", Mtime: same},
	}, now, 0, 0, TimeMtime)
	if len(got) != 2 || got[0].Path != "B.txt" || got[1].Path != "a.txt" {
		t.Fatalf("相同时间应按路径字节序：%+v", got)
	}
}

func TestParseTimeField(t *testing.T) {
	for _, in := range []string{TimeMtime, TimeAtime, TimeCtime, " mtime "} {
		got, err := ParseTimeField(in)
		if err != nil {
			t.Fatalf("ParseTimeField(%q) 应合法：%v", in, err)
		}
		if got != strings.TrimSpace(in) {
			t.Fatalf("ParseTimeField(%q)=%q", in, got)
		}
	}
	bads := []string{"", "  ", "MTIME", "birth", "btime", "nope", "atime,ctime"}
	for _, in := range bads {
		_, err := ParseTimeField(in)
		if err == nil || err.Code != CodeUsageError {
			t.Errorf("ParseTimeField(%q) 应 usage_error，得到 %v", in, err)
		}
	}
}

func TestSelectRecentByAtimeAndCtime(t *testing.T) {
	now := time.Date(2026, 9, 17, 12, 0, 0, 0, time.UTC)
	a := FileEntry{
		Path:  "a.txt",
		Mtime: now.Add(-time.Second),
		Atime: now.Add(-10 * time.Second),
		Ctime: now.Add(-3 * time.Second),
	}
	b := FileEntry{
		Path:  "b.txt",
		Mtime: now.Add(-8 * time.Second),
		Atime: now.Add(-time.Second),
		Ctime: now.Add(-20 * time.Second),
	}

	got := SelectRecent([]FileEntry{a, b}, now, 0, 0, TimeMtime)
	if len(got) != 2 || got[0].Path != "a.txt" {
		t.Fatalf("mtime 应 a 先：%+v", got)
	}
	got = SelectRecent([]FileEntry{a, b}, now, 0, 0, TimeAtime)
	if len(got) != 2 || got[0].Path != "b.txt" {
		t.Fatalf("atime 应 b 先：%+v", got)
	}
	got = SelectRecent([]FileEntry{a, b}, now, 5*time.Second, 0, TimeAtime)
	if len(got) != 1 || got[0].Path != "b.txt" {
		t.Fatalf("within 跟 atime：%+v", got)
	}
	edgeA := FileEntry{Path: "edge.txt", Mtime: now, Atime: now.Add(-5 * time.Second), Ctime: now}
	overA := FileEntry{Path: "over.txt", Mtime: now, Atime: now.Add(-5*time.Second - time.Nanosecond), Ctime: now}
	got = SelectRecent([]FileEntry{overA, edgeA}, now, 5*time.Second, 0, TimeAtime)
	if len(got) != 1 || got[0].Path != "edge.txt" {
		t.Fatalf("atime 精确边界应保留：%+v", got)
	}
	got = SelectRecent([]FileEntry{a, b}, now, 0, 0, TimeCtime)
	if len(got) != 2 || got[0].Path != "a.txt" {
		t.Fatalf("ctime 应 a 先：%+v", got)
	}
}
