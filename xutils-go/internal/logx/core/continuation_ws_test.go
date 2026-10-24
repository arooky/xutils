package core

import (
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

// 复现输入：第二行以四个空格开头，并在 child 后保留一个空格。
const contTrail = "    child "

func TestContinuationMessageKeepsTerminatorStrippedLine(t *testing.T) {
	if !strings.HasSuffix(contTrail, " ") {
		t.Fatal("夹具必须带尾部空格")
	}
	cases := []struct {
		name string
		body string
	}{
		{"lf", "2026-10-24T00:00:00Z INFO parent\n" + contTrail + "\n"},
		{"crlf", "2026-10-24T00:00:00Z INFO parent\r\n" + contTrail + "\r\n"},
		{"cr", "2026-10-24T00:00:00Z INFO parent\r" + contTrail + "\r"},
		{"no-nl", "2026-10-24T00:00:00Z INFO parent\n" + contTrail},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			ev := Extract(c.body)
			if len(ev) != 2 {
				t.Fatalf("事件数=%d %+v", len(ev), ev)
			}
			if ev[0].Message != "parent" || ev[0].Level != LevelInfo || !ev[0].HasTime || ev[0].Line != 1 {
				t.Fatalf("普通行应两端修剪：%+v", ev[0])
			}
			assertContinuation(t, ev[1], contTrail, ev[0])
			if ev[1].Line != 2 {
				t.Fatalf("行号=%d", ev[1].Line)
			}
		})
	}
}

func TestContinuationTrailingSpaceAcrossChunks(t *testing.T) {
	var split Extractor
	parent, err := split.Push("2026-10-24T00:00:00Z INFO parent\n    child")
	if err != nil || len(parent) != 1 || parent[0].Message != "parent" {
		t.Fatalf("未完成续行不得提前产出：%v %+v", err, parent)
	}
	done, err := split.Push(" \n")
	if err != nil || len(done) != 1 {
		t.Fatalf("补上尾空格后应成行：%v %+v", err, done)
	}
	assertContinuation(t, done[0], contTrail, parent[0])

	var crlf Extractor
	if _, err := crlf.Push("2026-10-24T00:00:00Z INFO parent\r\n    child \r"); err != nil {
		t.Fatal(err)
	}
	second, err := crlf.Push("\n")
	if err != nil || len(second) != 1 || second[0].Message != contTrail || second[0].Raw != contTrail {
		t.Fatalf("CRLF 跨块应保留尾空格：%v %+v", err, second)
	}

	var tail Extractor
	partial, err := tail.Push("2026-10-24T00:00:00Z INFO parent\n" + contTrail)
	if err != nil || len(partial) != 1 || partial[0].Message != "parent" {
		t.Fatalf("末行无换行应留在缓冲：%v %+v", err, partial)
	}
	flushed, err := tail.Flush()
	if err != nil || len(flushed) != 1 {
		t.Fatalf("Flush：%v %+v", err, flushed)
	}
	assertContinuation(t, flushed[0], contTrail, partial[0])

	uni := " \t\u00A0\u3000"
	var uniEx Extractor
	if _, err := uniEx.Push("2026-10-24T00:00:00Z INFO parent\n \t"); err != nil {
		t.Fatal(err)
	}
	uniEv, err := uniEx.Push("\u00A0\u3000\n")
	if err != nil || len(uniEv) != 1 || uniEv[0].Message != uni || uniEv[0].Raw != uni {
		t.Fatalf("跨块 Unicode 空白应原样保留：%v %+v", err, uniEv)
	}
}

func TestContinuationAllWhitespaceKept(t *testing.T) {
	blanks := []string{" ", "   ", "\t", "\t\t", " \t", " \t\u00A0", " \u3000\t"}
	for _, blank := range blanks {
		body := "2026-10-24T00:00:00Z INFO parent\n" + blank + "\n"
		ev := Extract(body)
		if len(ev) != 2 {
			t.Fatalf("全空白续行 %q 事件数=%d", blank, len(ev))
		}
		if ev[1].Message != blank || ev[1].Raw != blank {
			t.Fatalf("全空白续行 %q 被改成 message=%q raw=%q", blank, ev[1].Message, ev[1].Raw)
		}
		if ev[1].Level != LevelInfo || !ev[1].HasTime {
			t.Fatalf("全空白续行仍应继承：%+v", ev[1])
		}
	}
}

func TestLeadingWhitespaceWithoutPreviousEventStillTrimmed(t *testing.T) {
	ev := Extract("    child \n")
	if len(ev) != 1 {
		t.Fatalf("%+v", ev)
	}
	if ev[0].Message != "child" || ev[0].Raw != contTrail {
		t.Fatalf("没有上一条事件时按普通行两端修剪：message=%q raw=%q", ev[0].Message, ev[0].Raw)
	}
	if ev[0].HasTime || ev[0].Level != LevelUnknown || ev[0].Line != 1 {
		t.Fatalf("不得假装继承：%+v", ev[0])
	}

	tabbed := Extract("\tchild\t\n")
	if len(tabbed) != 1 || tabbed[0].Message != "child" || tabbed[0].Raw != "\tchild\t" {
		t.Fatalf("行首 tab 且无上一条：%+v", tabbed)
	}

	onlySpace := Extract("   \n")
	if len(onlySpace) != 1 || onlySpace[0].Message != "" || onlySpace[0].Raw != "   " || onlySpace[0].Level != LevelUnknown {
		t.Fatalf("无上一条的全空白行仍是普通行：%+v", onlySpace)
	}
}

func TestContinuationDoesNotCrossFilesAndSortUnchanged(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-10-24T00:00:02Z INFO later\n"+contTrail+"\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte(contTrail+"\n2026-10-24T00:00:01Z INFO earlier \n"), 0o644); err != nil {
		t.Fatal(err)
	}
	got := Scan([]string{a, b}, nil, Filter{})
	if got.ExitCode != ExitOK || got.Report == nil || len(got.Report.Events) != 4 {
		t.Fatalf("%+v", got)
	}
	ev := got.Report.Events
	if ev[0].Message != "earlier" || ev[0].Path != b || !ev[0].HasTime {
		t.Fatalf("普通行尾空格仍修剪，且按时间戳排在前面：%+v", ev[0])
	}
	if !strings.HasSuffix(ev[0].Raw, "earlier ") {
		t.Fatalf("raw 应保留普通行尾空格：%q", ev[0].Raw)
	}
	if ev[1].Message != "later" || ev[1].Path != a || ev[1].Line != 1 {
		t.Fatalf("排序第二应为 a 的父行：%+v", ev[1])
	}
	if ev[2].Message != contTrail || ev[2].Raw != contTrail || ev[2].Path != a || ev[2].Line != 2 || ev[2].Level != LevelInfo {
		t.Fatalf("同一文件续行保留尾空格并紧跟父行：%+v", ev[2])
	}
	if ev[2].Timestamp == nil || ev[1].Timestamp == nil || *ev[2].Timestamp != *ev[1].Timestamp {
		t.Fatalf("续行继承时间戳，排序键不变：%v %v", ev[2].Timestamp, ev[1].Timestamp)
	}
	if ev[3].Message != "child" || ev[3].Raw != contTrail || ev[3].Path != b || ev[3].HasTime || ev[3].Level != LevelUnknown {
		t.Fatalf("另一文件行首空白不得继承，message 仍两端修剪：%+v", ev[3])
	}
}

func TestNormalLineStillTrimsBothEnds(t *testing.T) {
	raw := "2026-10-24T00:00:00Z INFO\t parent \t\u00A0"
	ev := Extract(raw + "\n")
	if len(ev) != 1 || ev[0].Message != "parent" || ev[0].Raw != raw || ev[0].Level != LevelInfo {
		t.Fatalf("普通行两端修剪，raw 保留行内空白：%+v", ev)
	}
	flushed, err := func() ([]Event, *Error) {
		var x Extractor
		if _, err := x.Push(raw); err != nil {
			return nil, err
		}
		return x.Flush()
	}()
	if err != nil || len(flushed) != 1 || flushed[0].Message != "parent" {
		t.Fatalf("无换行的普通行仍修剪：%v %+v", err, flushed)
	}
}

func TestEmptyLineRulesUnchangedAroundContinuation(t *testing.T) {
	if ev := Extract("\n\n"); len(ev) != 0 {
		t.Fatalf("空行不产生事件：%+v", ev)
	}
	ev := Extract("2026-10-24T00:00:00Z INFO parent\n\n" + contTrail + "\n")
	if len(ev) != 2 || ev[0].Line != 1 || ev[1].Line != 3 {
		t.Fatalf("空行仍占行号：%+v", ev)
	}
	assertContinuation(t, ev[1], contTrail, ev[0])
}

func TestRegexAndContainsUsePreservedContinuationMessage(t *testing.T) {
	ev := Extract("2026-10-24T00:00:00Z INFO parent\n" + contTrail + "\n")
	if len(ev) != 2 || ev[0].Message != "parent" {
		t.Fatalf("夹具：%+v", ev)
	}
	space := Apply(ev, mustRegex(t, " $"))
	if len(space) != 1 || space[0].Message != contTrail {
		t.Fatalf(`regex " $" 应命中保留尾空格的续行：%+v`, space)
	}
	exact := Apply(ev, mustRegex(t, "^    child $"))
	if len(exact) != 1 || exact[0].Line != 2 {
		t.Fatalf("锚定到保留后的 message：%+v", exact)
	}
	if len(Apply(ev, mustRegex(t, "^    child$"))) != 0 {
		t.Fatal("不得再匹配被裁掉尾空格的 message")
	}
	if got := Apply(ev, mustContains(t, "child ")); len(got) != 1 || got[0].Message != contTrail {
		t.Fatalf("contains 应按保留后的 message：%+v", got)
	}
	if len(Apply(ev, mustContains(t, "parent "))) != 0 {
		t.Fatal("普通行 message 不含被修剪掉的尾空格")
	}
}

func TestFollowFlushKeepsContinuationTrailingSpace(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	body := "2026-10-24T00:00:00Z INFO parent\n" + contTrail
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	scanned := Scan([]string{p}, nil, Filter{})
	if scanned.ExitCode != ExitOK || scanned.Report == nil || len(scanned.Report.Events) != 2 || scanned.Report.Events[1].Message != contTrail {
		t.Fatalf("静态抽取：%+v", scanned)
	}

	var seen []string
	cur := time.Date(2026, 10, 24, 0, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	ctl := FollowCtl{
		Idle: 20 * time.Millisecond,
		Poll: time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			cur = cur.Add(d)
			mu.Unlock()
		},
		OnEvent: func(ev Event, _, _ int) {
			seen = append(seen, ev.Message)
		},
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil || len(got.Report.Events) != 2 {
		t.Fatalf("follow：%+v", got)
	}
	if got.Report.Events[1].Message != contTrail || got.Report.Events[1].Raw != contTrail {
		t.Fatalf("follow Flush 应保留尾空格：%+v", got.Report.Events[1])
	}
	if strings.Join(seen, "|") != "parent|"+contTrail {
		t.Fatalf("follow 回调顺序：%q", seen)
	}
	if got.Report.Events[0].Message != scanned.Report.Events[0].Message || got.Report.Events[1].Message != scanned.Report.Events[1].Message {
		t.Fatalf("follow 与静态抽取 message 不一致 follow=%q scan=%q", messages(got.Report.Events), messages(scanned.Report.Events))
	}

	filtered := ScanFollow([]string{p}, nil, mustRegex(t, " $"), ctl)
	if filtered.ExitCode != ExitOK || filtered.Report == nil || filtered.Report.Matched != 1 || filtered.Report.Events[0].Message != contTrail {
		t.Fatalf("follow regex 应按保留后的 message 命中 1 条：%+v", filtered.Report)
	}
}

func assertContinuation(t *testing.T, ev Event, want string, parent Event) {
	t.Helper()
	if ev.Message != want || ev.Raw != want {
		t.Fatalf("续行 message/raw=%q/%q 期望 %q", ev.Message, ev.Raw, want)
	}
	if ev.Level != parent.Level || ev.HasTime != parent.HasTime {
		t.Fatalf("继承级别：%+v parent=%+v", ev, parent)
	}
	if parent.HasTime && (ev.Timestamp == nil || parent.Timestamp == nil || *ev.Timestamp != *parent.Timestamp) {
		t.Fatalf("继承时间戳：%v vs %v", ev.Timestamp, parent.Timestamp)
	}
}
