package core

import (
	"bytes"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"
)

func mustContains(t *testing.T, raw string) Filter {
	t.Helper()
	f, err := WithContains(Filter{}, raw, true)
	if err != nil {
		t.Fatal(err)
	}
	return f
}

func TestWithContainsRejectsEmptyAndKeepsWhitespace(t *testing.T) {
	base, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	kept, err := WithContains(base, "", false)
	if err != nil || kept.HasContains || !kept.HasLevel {
		t.Fatalf("未传 flag 不得改过滤器：%+v %v", kept, err)
	}
	if _, err := WithContains(base, "", true); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("显式空串应为 invalid_input，得到 %v", err)
	}
	ws, err := WithContains(base, "  ", true)
	if err != nil || !ws.HasContains || ws.Contains != "  " || !ws.HasLevel {
		t.Fatalf("非空空白应原样保留且与级别取 AND：%+v %v", ws, err)
	}
}

func TestApplyContainsLiteralCaseUnicodeAndWhitespace(t *testing.T) {
	body := "" +
		"2026-01-02T00:00:00Z INFO Error\n" +
		"2026-01-02T00:00:01Z INFO error\n" +
		"2026-01-02T00:00:02Z INFO 完成\n" +
		"2026-01-02T00:00:03Z INFO a.b\n" +
		"2026-01-02T00:00:04Z INFO axb\n" +
		"2026-01-02T00:00:05Z INFO a.*\n"
	ev := Extract(body)

	got := Apply(ev, mustContains(t, "Error"))
	if len(got) != 1 || got[0].Message != "Error" {
		t.Fatalf("区分大小写：%+v", got)
	}
	got = Apply(ev, mustContains(t, "error"))
	if len(got) != 1 || got[0].Message != "error" {
		t.Fatalf("小写不得命中 Error：%+v", got)
	}
	got = Apply(ev, mustContains(t, "完成"))
	if len(got) != 1 || got[0].Message != "完成" {
		t.Fatalf("Unicode：%+v", got)
	}
	got = Apply(ev, mustContains(t, "a.b"))
	if len(got) != 1 || got[0].Message != "a.b" {
		t.Fatalf("点号按字面：%+v", got)
	}
	got = Apply(ev, mustContains(t, "a.*"))
	if len(got) != 1 || got[0].Message != "a.*" {
		t.Fatalf(".* 按字面：%+v", got)
	}
	got = Apply(ev, mustContains(t, "."))
	if len(got) != 2 || got[0].Message != "a.b" || got[1].Message != "a.*" {
		t.Fatalf("字面点不得匹配 axb：%+v", got)
	}

	padded := []Event{{Message: "  x"}}
	if len(Apply(padded, mustContains(t, "  x"))) != 1 {
		t.Fatal("针的首部空白应参与匹配")
	}
	if len(Apply(padded, mustContains(t, "x "))) != 0 {
		t.Fatal("针的尾部空白不得被 Trim")
	}
	if len(Apply([]Event{{Message: "x"}}, mustContains(t, " x"))) != 0 {
		t.Fatal("未 Trim 的前导空白不得匹配无空白 message")
	}
}

func TestApplyContainsUsesMessageNotRaw(t *testing.T) {
	ev := Extract("2026-01-02T00:00:00Z INFO plain\n")
	if len(ev) != 1 || !strings.Contains(ev[0].Raw, "INFO") || strings.Contains(ev[0].Message, "INFO") {
		t.Fatalf("夹具：%+v", ev)
	}
	if len(Apply(ev, mustContains(t, "INFO"))) != 0 {
		t.Fatal("Raw 含 INFO 但 Message 不含，不得命中")
	}
	if len(Apply(ev, mustContains(t, "2026-01-02"))) != 0 {
		t.Fatal("时间戳只在 Raw 中，不得命中")
	}
	if len(Apply(ev, mustContains(t, "plain"))) != 1 {
		t.Fatal("应命中 message")
	}
}

func TestApplyContainsContinuationInheritsWhenParentMisses(t *testing.T) {
	body := "2026-01-02T00:00:00Z INFO parent-miss\n    only-needle\n"
	all := Extract(body)
	if len(all) != 2 || all[1].Level != LevelInfo || !all[1].HasTime {
		t.Fatalf("续行应先继承：%+v", all)
	}
	got := Apply(all, mustContains(t, "only-needle"))
	if len(got) != 1 {
		t.Fatalf("不得自动附带父行：%+v", got)
	}
	if got[0].Message != all[1].Message || got[0].Level != all[0].Level || !got[0].HasTime {
		t.Fatalf("父行未命中不得破坏继承：%+v", got[0])
	}
	if got[0].Timestamp == nil || all[0].Timestamp == nil || *got[0].Timestamp != *all[0].Timestamp {
		t.Fatalf("应继承父行时间戳：%+v parent=%+v", got[0], all[0])
	}
}

func TestApplyContainsAndLevel(t *testing.T) {
	body := "" +
		"2026-01-02T00:00:00Z INFO needle\n" +
		"2026-01-02T00:00:01Z ERROR other\n" +
		"2026-01-02T00:00:02Z ERROR needle\n"
	f, err := ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	f, err = WithContains(f, "needle", true)
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(Extract(body), f)
	if len(got) != 1 || got[0].Message != "needle" || got[0].Level != LevelError {
		t.Fatalf("级别与 contains 应取 AND：%+v", got)
	}
}

func TestExtractorChunkAndFlushThenContains(t *testing.T) {
	var x Extractor
	partial, err := x.Push("2026-01-02T00:00:00Z INFO nee")
	if err != nil || len(partial) != 0 {
		t.Fatalf("跨块未成行不得提前产出：%v %+v", err, partial)
	}
	done, err := x.Push("dle-跨块\n")
	if err != nil {
		t.Fatal(err)
	}
	got := Apply(done, mustContains(t, "needle-跨块"))
	if len(got) != 1 || got[0].Message != "needle-跨块" {
		t.Fatalf("跨块完成后应按 message 过滤：%+v", got)
	}

	var y Extractor
	if _, err := y.Push("2026-01-02T00:00:01Z INFO flush-needle"); err != nil {
		t.Fatal(err)
	}
	tail, err := y.Flush()
	if err != nil {
		t.Fatal(err)
	}
	got = Apply(tail, mustContains(t, "flush-needle"))
	if len(got) != 1 || got[0].Message != "flush-needle" {
		t.Fatalf("Flush 未完成行仍过滤 message：%+v", got)
	}
	if len(Apply(tail, mustContains(t, "nope"))) != 0 {
		t.Fatal("Flush 行未命中应丢弃")
	}
}

func TestScanContainsMultiFileStdinZeroAndEmpty(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-01-02T00:00:02Z INFO aaa-needle\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("2026-01-02T00:00:01Z INFO bbb-needle\n2026-01-02T00:00:03Z INFO nope\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	f := mustContains(t, "needle")
	got := Scan([]string{a, b}, nil, f)
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if got.Report.Scanned != 3 || got.Report.Matched != 2 || len(got.Report.Events) != 2 {
		t.Fatalf("scanned 含未命中：%+v", got.Report)
	}
	if got.Report.Events[0].Message != "bbb-needle" || got.Report.Events[1].Message != "aaa-needle" {
		t.Fatalf("多文件仍按时间戳合并：%+v", got.Report.Events)
	}
	if got.Report.Contains == nil || *got.Report.Contains != "needle" {
		t.Fatalf("contains=%v", got.Report.Contains)
	}

	in := bytes.NewReader([]byte("2026-01-02T00:00:00Z INFO from-stdin-needle\n2026-01-02T00:00:01Z INFO other\n"))
	stdinGot := Scan([]string{"-"}, in, f)
	if stdinGot.ExitCode != ExitOK || stdinGot.Report == nil || stdinGot.Report.Matched != 1 {
		t.Fatalf("stdin：%+v", stdinGot)
	}
	if stdinGot.Report.Path != "-" || stdinGot.Report.Events[0].Message != "from-stdin-needle" {
		t.Fatalf("%+v", stdinGot.Report)
	}

	none := filepath.Join(dir, "none.log")
	if err := os.WriteFile(none, []byte("2026-01-02T00:00:00Z INFO plain\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	zero := Scan([]string{none}, nil, f)
	if zero.ExitCode != ExitOK || zero.Report == nil || zero.Report.Scanned != 1 || zero.Report.Matched != 0 || len(zero.Report.Events) != 0 {
		t.Fatalf("0 命中仍成功：%+v", zero)
	}
	if zero.Report.Contains == nil || *zero.Report.Contains != "needle" {
		t.Fatalf("空结果仍带 contains：%v", zero.Report.Contains)
	}

	plain := Scan([]string{none}, nil, Filter{})
	if plain.Report == nil || plain.Report.Contains != nil || plain.Report.Matched != 1 {
		t.Fatalf("未传 contains 字段应省略且行为不变：%+v", plain.Report)
	}

	emptyDir := filepath.Join(dir, "empty")
	if err := os.Mkdir(emptyDir, 0o755); err != nil {
		t.Fatal(err)
	}
	empty := Scan([]string{emptyDir}, nil, f)
	if empty.ExitCode != ExitOK || empty.Report == nil || empty.Report.Scanned != 0 || empty.Report.Matched != 0 {
		t.Fatalf("空目录：%+v", empty)
	}
	if empty.Report.Contains == nil || *empty.Report.Contains != "needle" {
		t.Fatalf("空目录报告应带 contains：%v", empty.Report.Contains)
	}

	noNL := filepath.Join(dir, "flush.log")
	if err := os.WriteFile(noNL, []byte("2026-01-02T00:00:00Z INFO flush-needle"), 0o644); err != nil {
		t.Fatal(err)
	}
	flushed := Scan([]string{noNL}, nil, mustContains(t, "flush-needle"))
	if flushed.ExitCode != ExitOK || flushed.Report == nil || flushed.Report.Matched != 1 {
		t.Fatalf("无结尾换行仍应 Flush 后过滤：%+v", flushed)
	}
}

func boundedFollow(idle time.Duration, onSleep func()) FollowCtl {
	cur := time.Date(2026, 10, 23, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	fired := false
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
			if onSleep != nil && !fired {
				fired = true
				onSleep()
			}
			cur = cur.Add(d)
		},
	}
}

// 有限stdin由独立读协程提供，不能把Gosched次数当作已经过去的墙钟时间。
// 保留5秒预算；跨块/EOF正例使用真实时钟，文件追加/轮转的假时钟与超时负例不变。
func finiteStdinFollow() FollowCtl {
	return FollowCtl{Timeout: 5 * time.Second, Poll: time.Millisecond, Now: time.Now, Sleep: time.Sleep}
}

func TestFollowContainsInitialAppendAndRotate(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	initial := "2026-01-02T00:00:00Z INFO keep-me\n2026-01-02T00:00:01Z INFO drop-me\n"
	if err := os.WriteFile(p, []byte(initial), 0o644); err != nil {
		t.Fatal(err)
	}
	f := mustContains(t, "keep")
	got := ScanFollow([]string{p}, nil, f, boundedFollow(30*time.Millisecond, func() {
		fh, err := os.OpenFile(p, os.O_APPEND|os.O_WRONLY, 0)
		if err != nil {
			t.Errorf("追加：%v", err)
			return
		}
		_, _ = fh.WriteString("2026-01-02T00:00:02Z INFO keep-two\n")
		_ = fh.Close()
	}))
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if got.Report.Scanned != 3 || got.Report.Matched != 2 {
		t.Fatalf("追加后 scanned/matched：%+v", got.Report)
	}
	if len(got.Report.Events) != 2 || got.Report.Events[0].Message != "keep-me" || got.Report.Events[1].Message != "keep-two" {
		t.Fatalf("初始命中在前，追加不重排，未命中不出现：%+v", got.Report.Events)
	}
	if got.Report.Contains == nil || *got.Report.Contains != "keep" {
		t.Fatalf("follow 报告应带 contains：%v", got.Report.Contains)
	}

	rot := filepath.Join(dir, "rot.log")
	const (
		oldBody = "2026-01-02T00:00:00Z INFO old-needle\nDANGLINGneedle"
		newBody = "2026-01-02T00:00:01Z INFO prefix-needle\n2026-01-02T00:00:02Z INFO other\n"
	)
	if err := os.WriteFile(rot, []byte(oldBody), 0o644); err != nil {
		t.Fatal(err)
	}
	rotated := ScanFollow([]string{rot}, nil, mustContains(t, "needle"), boundedFollow(30*time.Millisecond, func() {
		replacePathWithNewFile(t, rot, newBody)
	}))
	if rotated.ExitCode != ExitOK || rotated.Report == nil {
		t.Fatalf("%+v", rotated)
	}
	if rotated.Report.Scanned != 3 || rotated.Report.Matched != 2 {
		t.Fatalf("轮转 scanned 应含新文件未命中、不含被丢弃片段：%+v", rotated.Report)
	}
	var sawOld, sawPrefix, sawOther, sawDangling bool
	for _, ev := range rotated.Report.Events {
		switch ev.Message {
		case "old-needle":
			sawOld = true
		case "prefix-needle":
			sawPrefix = true
		case "other":
			sawOther = true
		}
		if strings.Contains(ev.Raw, "DANGLING") || strings.Contains(ev.Message, "DANGLING") {
			sawDangling = true
		}
	}
	if !sawOld || !sawPrefix || sawOther || sawDangling {
		t.Fatalf("轮转过滤：%+v", rotated.Report.Events)
	}
}

func TestFollowContainsStdinChunksAndFlush(t *testing.T) {
	ctl := finiteStdinFollow()
	in := &chunkReader{parts: [][]byte{
		[]byte("2026-01-02T00:00:00Z INFO nee"),
		[]byte("dle\n2026-01-02T00:00:01Z INFO other\n"),
	}}
	got := ScanFollow([]string{"-"}, in, mustContains(t, "needle"), ctl)
	if got.ExitCode != ExitOK || got.Report == nil || got.Report.Scanned != 2 || got.Report.Matched != 1 {
		t.Fatalf("stdin 跨块：%+v", got)
	}
	if got.Report.Events[0].Message != "needle" || got.Report.Contains == nil {
		t.Fatalf("%+v", got.Report)
	}

	flushIn := &chunkReader{parts: [][]byte{
		[]byte("2026-01-02T00:00:00Z INFO flush-needle"),
	}}
	flushed := ScanFollow([]string{"-"}, flushIn, mustContains(t, "flush-needle"), finiteStdinFollow())
	if flushed.ExitCode != ExitOK || flushed.Report == nil || flushed.Report.Matched != 1 {
		t.Fatalf("stdin Flush：%+v", flushed)
	}
	if flushed.Report.Events[0].Message != "flush-needle" {
		t.Fatalf("%+v", flushed.Report.Events)
	}
}

func TestFollowContainsEmptyDirStillStamps(t *testing.T) {
	dir := t.TempDir()
	got := ScanFollow([]string{dir}, nil, mustContains(t, "needle"), boundedFollow(20*time.Millisecond, nil))
	if got.ExitCode != ExitOK || got.Report == nil || got.Report.Scanned != 0 || got.Report.Matched != 0 {
		t.Fatalf("%+v", got)
	}
	if got.Report.Contains == nil || *got.Report.Contains != "needle" || len(got.Report.Events) != 0 {
		t.Fatalf("空目录 follow 应带 contains：%+v", got.Report)
	}
}
