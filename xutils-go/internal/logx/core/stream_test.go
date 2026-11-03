package core

import (
	"fmt"
	"math/rand"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"
)

// ev 造一条合成事件；Line 唯一，便于与 SelectContext 结果逐条对照。
func ev(line int, msg string) Event {
	return Event{Line: line, Level: LevelInfo, Rank: 2, Message: msg, Raw: msg}
}

// trace 把事件渲染成 "role:message"，便于整串比较。
func trace(evs []Event) string {
	parts := make([]string, len(evs))
	for i, e := range evs {
		parts[i] = e.Role + ":" + e.Message
	}
	return strings.Join(parts, ",")
}

// feed 逐条喂入状态机，hit 由消息前缀 "HIT" 决定。
func feed(w *StreamWindow, msgs ...string) []Event {
	var out []Event
	for i, m := range msgs {
		out = append(out, w.Push(ev(i+1, m), strings.HasPrefix(m, "HIT"))...)
	}
	return out
}

func ctxOf(before, after int) Context {
	return Context{Before: intPtr(before), After: intPtr(after)}
}

func TestStreamWindowStateMachine(t *testing.T) {
	cases := []struct {
		name          string
		before, after int
		msgs          []string
		want          string
	}{
		{"B 缓冲只留最近 B 条", 2, 0, []string{"a", "b", "c", "HIT1"}, "context:b,context:c,match:HIT1"},
		{"A 计数补完即停", 0, 2, []string{"HIT1", "d", "e", "f"}, "match:HIT1,context:d,context:e"},
		{"窗口内再次命中重置为 A 而非累加", 0, 2, []string{"HIT1", "x", "HIT2", "y", "z", "w"}, "match:HIT1,context:x,match:HIT2,context:y,context:z"},
		{"已输出不重复", 2, 2, []string{"HIT1", "a", "HIT2", "b"}, "match:HIT1,context:a,match:HIT2,context:b"},
		{"相邻命中各自为 match", 1, 1, []string{"HIT1", "HIT2"}, "match:HIT1,match:HIT2"},
		{"显式 0 只有命中", 0, 0, []string{"a", "HIT1", "b"}, "match:HIT1"},
		{"命中前不足 B 条", 3, 0, []string{"a", "HIT1"}, "context:a,match:HIT1"},
		{"after 补完后的事件可作下一条命中的前文", 1, 1, []string{"HIT1", "a", "b", "c", "HIT2"}, "match:HIT1,context:a,context:c,match:HIT2"},
		{"零命中不输出", 2, 2, []string{"a", "b"}, ""},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			w := NewStreamWindow(ctxOf(tc.before, tc.after))
			if got := trace(feed(w, tc.msgs...)); got != tc.want {
				t.Fatalf("got %q want %q", got, tc.want)
			}
		})
	}
}

func TestStreamWindowUnspecifiedDirectionCountsAsZero(t *testing.T) {
	w := NewStreamWindow(Context{After: intPtr(1)})
	if got := trace(feed(w, "a", "HIT1", "b", "c")); got != "match:HIT1,context:b" {
		t.Fatalf("未指定 before 按 0：%q", got)
	}
}

func TestStreamWindowReset(t *testing.T) {
	w := NewStreamWindow(ctxOf(1, 1))
	w.Push(ev(1, "a"), false)
	w.Reset()
	if got := trace(w.Push(ev(2, "HIT1"), true)); got != "match:HIT1" {
		t.Fatalf("Reset 应清空前缓冲：%q", got)
	}
	w.Reset()
	if got := w.Push(ev(3, "b"), false); len(got) != 0 {
		t.Fatalf("Reset 应清空 after 剩余计数：%q", trace(got))
	}
}

func TestStreamWindowContinuationLineIsOwnEvent(t *testing.T) {
	events := Extract("2026-01-01T00:00:00Z INFO before\n2026-01-01T00:00:01Z ERROR boom\n    at Worker.Run line 42\n2026-01-01T00:00:02Z INFO after\n")
	f := mustContains(t, "boom")
	w := NewStreamWindow(ctxOf(0, 1))
	var out []Event
	for _, e := range events {
		out = append(out, w.Push(e, f.Match(e))...)
	}
	if got := trace(out); got != "match:boom,context:    at Worker.Run line 42" {
		t.Fatalf("续行应作为独立 context 事件：%q", got)
	}
	w2 := NewStreamWindow(ctxOf(1, 0))
	out = nil
	at := mustContains(t, "Worker.Run")
	for _, e := range events {
		out = append(out, w2.Push(e, at.Match(e))...)
	}
	if got := trace(out); got != "context:boom,match:    at Worker.Run line 42" {
		t.Fatalf("续行命中时前文是父行：%q", got)
	}
}

// 性质：逐条 Push 的输出与对整段调用 SelectContext 完全相同。
func TestStreamWindowEquivalentToSelectContext(t *testing.T) {
	rng := rand.New(rand.NewSource(20261103))
	f := mustContains(t, "HIT")
	for round := 0; round < 2000; round++ {
		n := rng.Intn(25)
		events := make([]Event, n)
		for i := range events {
			if rng.Intn(4) == 0 {
				events[i] = ev(i+1, fmt.Sprintf("HIT%d", i))
			} else {
				events[i] = ev(i+1, fmt.Sprintf("x%d", i))
			}
		}
		c := ctxOf(rng.Intn(5), rng.Intn(5))
		want, direct := SelectContext(events, f, c)
		w := NewStreamWindow(c)
		var got []Event
		hits := 0
		for _, e := range events {
			out := w.Push(e, f.Match(e))
			for _, o := range out {
				if o.Role == RoleMatch {
					hits++
				}
			}
			got = append(got, out...)
		}
		if trace(got) != trace(want) || hits != direct {
			t.Fatalf("round %d B=%d A=%d\n got %s\nwant %s", round, *c.Before, *c.After, trace(got), trace(want))
		}
	}
}

// steppedFollow 是假时钟：第 k 次休眠执行 steps[k]，用于逐轮追加/轮转。
func steppedFollow(idle time.Duration, steps ...func()) FollowCtl {
	cur := time.Date(2026, 11, 3, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	k := 0
	return FollowCtl{
		Idle:    idle,
		Timeout: 5 * time.Second,
		Poll:    10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			runtime.Gosched()
			mu.Lock()
			defer mu.Unlock()
			if k < len(steps) {
				steps[k]()
			}
			k++
			cur = cur.Add(d)
		},
	}
}

func appendTo(t *testing.T, path, body string) func() {
	return func() {
		fh, err := os.OpenFile(path, os.O_APPEND|os.O_WRONLY, 0)
		if err != nil {
			t.Errorf("追加：%v", err)
			return
		}
		defer fh.Close()
		if _, err := fh.WriteString(body); err != nil {
			t.Errorf("追加：%v", err)
		}
	}
}

func writeFollowLog(t *testing.T, dir, name, body string) string {
	t.Helper()
	p := filepath.Join(dir, name)
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

func lines(msgs ...string) string {
	var b strings.Builder
	for i, m := range msgs {
		fmt.Fprintf(&b, "2026-01-01T00:00:%02dZ INFO %s\n", i, m)
	}
	return b.String()
}

type emitted struct {
	role    string
	msg     string
	matched int
	scanned int
}

func recordEvents(ctl *FollowCtl) *[]emitted {
	var got []emitted
	ctl.OnEvent = func(e Event, scanned, matched int) {
		got = append(got, emitted{e.Role, e.Message, matched, scanned})
	}
	return &got
}

func TestFollowContextContinuesFromInitialPhase(t *testing.T) {
	dir := t.TempDir()
	p := writeFollowLog(t, dir, "app.log", lines("HIT1", "x", "y"))
	f := mustContains(t, "HIT")
	ctl := steppedFollow(30*time.Millisecond, appendTo(t, p, lines("z", "HIT2", "w")))
	rec := recordEvents(&ctl)
	got := ScanFollowExclude([]string{p}, nil, f, ctl, nil, ctxOf(1, 1))
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	// 初始阶段：HIT1 与后文 x；y 留在前缓冲但被追加的 z 挤出（B=1）。
	if s := trace(got.Report.Events); s != "match:HIT1,context:x,context:z,match:HIT2,context:w" {
		t.Fatalf("衔接：%s", s)
	}
	if got.Report.Scanned != 6 || got.Report.Matched != 2 {
		t.Fatalf("scanned/matched=%d/%d", got.Report.Scanned, got.Report.Matched)
	}
	if got.Report.BeforeContext == nil || *got.Report.BeforeContext != 1 || got.Report.AfterContext == nil || *got.Report.AfterContext != 1 {
		t.Fatalf("报告应回显窗口：%+v", got.Report)
	}
	want := []emitted{
		{RoleMatch, "HIT1", 1, 3},
		{RoleContext, "x", 1, 3},
		{RoleContext, "z", 1, 5},
		{RoleMatch, "HIT2", 2, 5},
		{RoleContext, "w", 2, 6},
	}
	if fmt.Sprint(*rec) != fmt.Sprint(want) {
		t.Fatalf("OnEvent 序列\n got %v\nwant %v", *rec, want)
	}

	// 初始末尾是命中且 A>0：之后追加的事件仍补作 context。
	q := writeFollowLog(t, dir, "tail.log", lines("a", "HIT1"))
	ctl2 := steppedFollow(30*time.Millisecond, appendTo(t, q, lines("b", "c", "d")))
	got2 := ScanFollowExclude([]string{q}, nil, f, ctl2, nil, Context{After: intPtr(2)})
	if s := trace(got2.Report.Events); s != "match:HIT1,context:b,context:c" {
		t.Fatalf("初始末尾命中的 after 窗口应延续：%s", s)
	}
	if got2.Report.BeforeContext != nil {
		t.Fatalf("未指定 before 不得回显")
	}
}

func TestFollowContextMultipleAppendRoundsNoDuplicates(t *testing.T) {
	dir := t.TempDir()
	p := writeFollowLog(t, dir, "app.log", lines("a"))
	f := mustContains(t, "HIT")
	ctl := steppedFollow(30*time.Millisecond,
		appendTo(t, p, lines("b", "HIT1")),
		appendTo(t, p, lines("c")),
		appendTo(t, p, lines("HIT2", "d")),
		appendTo(t, p, lines("e", "f")),
	)
	got := ScanFollowExclude([]string{p}, nil, f, ctl, nil, ctxOf(2, 1))
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if s := trace(got.Report.Events); s != "context:a,context:b,match:HIT1,context:c,match:HIT2,context:d" {
		t.Fatalf("逐轮追加：%s", s)
	}
	if got.Report.Scanned != 8 || got.Report.Matched != 2 {
		t.Fatalf("scanned/matched=%d/%d", got.Report.Scanned, got.Report.Matched)
	}
}

func TestFollowContextRotationAndTruncationReset(t *testing.T) {
	dir := t.TempDir()
	f := mustContains(t, "HIT")

	// 轮转清空前缓冲：旧文件末尾的 b 不得成为新文件命中的前文。
	rot := writeFollowLog(t, dir, "rot.log", lines("a", "b"))
	got := ScanFollowExclude([]string{rot}, nil, f, steppedFollow(30*time.Millisecond, func() {
		replacePathWithNewFile(t, rot, lines("HIT1"))
	}), nil, ctxOf(1, 0))
	if s := trace(got.Report.Events); s != "match:HIT1" {
		t.Fatalf("轮转后前缓冲应清空：%s", s)
	}

	// 轮转清空 after 剩余计数。
	rot2 := writeFollowLog(t, dir, "rot2.log", lines("HIT1"))
	got = ScanFollowExclude([]string{rot2}, nil, f, steppedFollow(30*time.Millisecond, func() {
		replacePathWithNewFile(t, rot2, lines("n1", "n2"))
	}), nil, ctxOf(0, 2))
	if s := trace(got.Report.Events); s != "match:HIT1" || got.Report.Scanned != 3 {
		t.Fatalf("轮转后 after 计数应清零：%s scanned=%d", s, got.Report.Scanned)
	}

	// 截断（同一文件变小）同样清空。
	tr := writeFollowLog(t, dir, "trunc.log", lines("x", "HIT1"))
	got = ScanFollowExclude([]string{tr}, nil, f, steppedFollow(30*time.Millisecond, func() {
		if err := os.WriteFile(tr, []byte(lines("y")), 0o644); err != nil {
			t.Errorf("截断：%v", err)
		}
	}), nil, ctxOf(1, 1))
	if s := trace(got.Report.Events); s != "context:x,match:HIT1" || got.Report.Scanned != 3 {
		t.Fatalf("截断后 after 计数应清零：%s scanned=%d", s, got.Report.Scanned)
	}
	tr2 := writeFollowLog(t, dir, "trunc2.log", lines("p", "q", "r", "s"))
	got = ScanFollowExclude([]string{tr2}, nil, f, steppedFollow(30*time.Millisecond, func() {
		if err := os.WriteFile(tr2, []byte(lines("HIT1")), 0o644); err != nil {
			t.Errorf("截断：%v", err)
		}
	}), nil, ctxOf(2, 0))
	if s := trace(got.Report.Events); s != "match:HIT1" {
		t.Fatalf("截断后前缓冲应清空：%s", s)
	}
}

func TestFollowContextDoesNotCrossFiles(t *testing.T) {
	dir := t.TempDir()
	a := writeFollowLog(t, dir, "a.log", "2026-01-01T00:00:01Z INFO x\n2026-01-01T00:00:03Z INFO HIT-a\n")
	b := writeFollowLog(t, dir, "b.log", "2026-01-01T00:00:02Z INFO from-b\n")
	f := mustContains(t, "HIT")
	ctl := steppedFollow(30*time.Millisecond,
		appendTo(t, b, "2026-01-01T00:00:04Z INFO b-after\n"),
		appendTo(t, a, "2026-01-01T00:00:05Z INFO a-after\n"),
		appendTo(t, b, "2026-01-01T00:00:06Z INFO HIT-b\n"),
	)
	got := ScanFollowExclude([]string{dir}, nil, f, ctl, nil, ctxOf(1, 1))
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	// 初始阶段按文件选窗再合并：a 的 x 与 HIT-a；b 的 from-b 不是 a 的前文。
	// 跟随阶段：b-after 不是 HIT-a 的后文；a-after 是；HIT-b 的前文是 b 自己的 b-after。
	want := "context:x,match:HIT-a,context:a-after,context:b-after,match:HIT-b"
	if s := trace(got.Report.Events); s != want {
		t.Fatalf("got %s\nwant %s", s, want)
	}
	for _, e := range got.Report.Events {
		if (strings.HasPrefix(e.Message, "a-") || e.Message == "x" || e.Message == "HIT-a") != (filepath.Base(e.Path) == "a.log") {
			t.Fatalf("事件来源错乱：%+v", e)
		}
	}
	if got.Report.Scanned != 6 || got.Report.Matched != 2 {
		t.Fatalf("scanned/matched=%d/%d", got.Report.Scanned, got.Report.Matched)
	}
}

func TestFollowContextStdinChunksCRLFAndBOM(t *testing.T) {
	f := mustContains(t, "HIT")
	run := func(parts ...string) string {
		bs := make([][]byte, len(parts))
		for i, p := range parts {
			bs[i] = []byte(p)
		}
		got := ScanFollowExclude([]string{"-"}, &chunkReader{parts: bs}, f, steppedFollow(30*time.Millisecond), nil, ctxOf(1, 1))
		if got.ExitCode != ExitOK || got.Report == nil {
			t.Fatalf("%+v", got)
		}
		if got.Report.Matched != 1 || got.Report.Scanned != 4 {
			t.Fatalf("scanned/matched=%d/%d", got.Report.Scanned, got.Report.Matched)
		}
		return trace(got.Report.Events)
	}
	lf := run("2026-01-01T00:00:00Z INFO a\n2026-01-01T00:00:01Z IN", "FO b\n2026-01-01T00:00:02Z ERROR HIT\n", "2026-01-01T00:00:03Z INFO c")
	crlf := run("\xEF\xBB\xBF2026-01-01T00:00:00Z INFO a\r\n2026-01-01T00:00:01Z INFO b\r", "\n2026-01-01T00:00:02Z ERROR HIT\r\n2026-01-01T00:00:03Z INFO c\r\n")
	if lf != "context:b,match:HIT,context:c" || crlf != lf {
		t.Fatalf("LF=%s CRLF+BOM=%s", lf, crlf)
	}
}

func TestFollowWithoutContextUnchanged(t *testing.T) {
	dir := t.TempDir()
	p := writeFollowLog(t, dir, "app.log", lines("a", "HIT1"))
	f := mustContains(t, "HIT")
	ctl := steppedFollow(30*time.Millisecond, appendTo(t, p, lines("b", "HIT2")))
	rec := recordEvents(&ctl)
	got := ScanFollowExclude([]string{p}, nil, f, ctl, nil, Context{})
	if s := trace(got.Report.Events); s != ":HIT1,:HIT2" {
		t.Fatalf("未启用上下文不得写 role 或补邻居：%s", s)
	}
	if got.Report.BeforeContext != nil || got.Report.AfterContext != nil || got.Report.Matched != 2 || got.Report.Scanned != 4 {
		t.Fatalf("%+v", got.Report)
	}
	if fmt.Sprint(*rec) != fmt.Sprint([]emitted{{"", "HIT1", 1, 2}, {"", "HIT2", 2, 4}}) {
		t.Fatalf("OnEvent：%v", *rec)
	}
}
