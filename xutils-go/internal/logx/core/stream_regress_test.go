package core

import (
	"bytes"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestPushCRLFSplitAcrossChunksKeepsOneLine(t *testing.T) {
	var x Extractor
	first, err := x.Push("2026-01-02T00:00:00Z INFO a\r")
	if err != nil {
		t.Fatal(err)
	}
	if len(first) != 0 {
		t.Fatalf("CRLF 的 CR 落在块尾时不应提前切行，得到 %+v", first)
	}
	second, err := x.Push("\n2026-01-02T00:00:01Z INFO b\n")
	if err != nil {
		t.Fatal(err)
	}
	tail, err := x.Flush()
	if err != nil {
		t.Fatal(err)
	}
	got := append(second, tail...)
	if len(got) != 2 || got[0].Line != 1 || got[1].Line != 2 {
		t.Fatalf("行号应为 1,2，得到 %+v", got)
	}
	if got[0].Message != "a" || got[1].Message != "b" {
		t.Fatalf("消息=%q %q", got[0].Message, got[1].Message)
	}
}

func TestPushMultibyteAndBOMSplitAcrossChunks(t *testing.T) {
	you := []byte("你") // EF BB? no, E4 BD A0
	if len(you) != 3 {
		t.Fatalf("你 的 UTF-8 长度=%d", len(you))
	}
	var x Extractor
	head := append([]byte("2026-01-02T00:00:00Z INFO "), you[:2]...)
	if _, err := x.Push(string(head)); err != nil {
		t.Fatalf("半个合法字符不应在未成行时被拒绝：%v", err)
	}
	rest := append(append([]byte{}, you[2:]...), '\n')
	ev, err := x.Push(string(rest))
	if err != nil {
		t.Fatal(err)
	}
	if len(ev) != 1 || ev[0].Message != "你" {
		t.Fatalf("跨块合法字符被拒绝或替换：%+v err=%v", ev, err)
	}
	if bytes.Contains([]byte(ev[0].Message), []byte{0xEF, 0xBF, 0xBD}) {
		t.Fatal("不得把合法字符替换成 U+FFFD")
	}

	bom := []byte{0xEF, 0xBB, 0xBF}
	var y Extractor
	if _, err := y.Push(string(bom[:2])); err != nil {
		t.Fatal(err)
	}
	body := append(append([]byte{}, bom[2:]...), []byte("2026-01-02T00:00:00Z INFO hi\n")...)
	ev, err = y.Push(string(body))
	if err != nil {
		t.Fatal(err)
	}
	tail, err := y.Flush()
	if err != nil {
		t.Fatal(err)
	}
	ev = append(ev, tail...)
	if len(ev) != 1 || ev[0].Message != "hi" || ev[0].Raw != "2026-01-02T00:00:00Z INFO hi" {
		t.Fatalf("跨块 BOM 未剥离：%+v", ev)
	}
}

func TestPushRejectsInvalidAndNULWithoutReplacement(t *testing.T) {
	var x Extractor
	ev, err := x.Push("2026-01-02T00:00:00Z INFO \xff\n")
	if err == nil || err.Code != CodeInvalidEncoding {
		t.Fatalf("非法 UTF-8 应 invalid_encoding，ev=%+v err=%v", ev, err)
	}
	var y Extractor
	if _, err := y.Push("2026-01-02T00:00:00Z INFO \xe4\xbd"); err != nil {
		t.Fatalf("行未结束的截断序列应留在缓冲：%v", err)
	}
	if _, err := y.Flush(); err == nil || err.Code != CodeInvalidEncoding {
		t.Fatalf("Flush 截断序列应拒绝，得到 %v", err)
	}
	var z Extractor
	if _, err := z.Push("a\x00b\n"); err == nil || err.Code != CodeBinaryFile {
		t.Fatalf("NUL 应为 binary_file，得到 %v", err)
	}
}

func TestContinuationDoesNotCrossFiles(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-01-02T00:00:00Z ERROR boom\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("    at other\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	got := Scan([]string{a, b}, nil, Filter{})
	if got.ExitCode != ExitOK || got.Report == nil || len(got.Report.Events) != 2 {
		t.Fatalf("%+v", got)
	}
	second := got.Report.Events[1]
	if second.Level != LevelUnknown || second.HasTime {
		t.Fatalf("续行不得跨文件：%+v", second)
	}
}

func TestApplyRelativeWindowInclusiveOnce(t *testing.T) {
	now := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	f, err := ParseFilter("", "10m", "5m", now)
	if err != nil {
		t.Fatal(err)
	}
	later := now.Add(time.Hour)
	f2, err := ParseFilter("", "10m", "5m", later)
	if err != nil {
		t.Fatal(err)
	}
	if f.Since.Equal(*f2.Since) || f.Until.Equal(*f2.Until) {
		t.Fatal("相对窗必须随注入的 now 变化；调用方只能冻结一次")
	}
	since := now.Add(-10 * time.Minute).Format(time.RFC3339Nano)
	until := now.Add(5 * time.Minute).Format(time.RFC3339Nano)
	body := since + " INFO lo\n" + until + " INFO hi\n" +
		now.Add(-10*time.Minute-time.Nanosecond).Format(time.RFC3339Nano) + " INFO out\n"
	got := Apply(Extract(body), f)
	if len(got) != 2 || got[0].Message != "lo" || got[1].Message != "hi" {
		t.Fatalf("端点应包含：%+v", got)
	}
}

func TestFollowShrinkResetsLineAndContinuation(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte("2026-01-02T00:00:02Z ERROR boom-with-a-long-message\n    at old\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	phase := 0
	ctl := FollowCtl{
		Idle: 30 * time.Millisecond,
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			defer mu.Unlock()
			if phase == 0 {
				phase = 1
				if err := os.WriteFile(p, []byte("    orphan\n2026-01-02T00:00:09Z INFO next\n"), 0o644); err != nil {
					t.Errorf("shrink: %v", err)
				}
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	var next *Event
	for i := range got.Report.Events {
		if got.Report.Events[i].Message == "next" {
			next = &got.Report.Events[i]
		}
	}
	if next == nil || next.Line != 2 {
		t.Fatalf("缩小后行号应重置，next=%+v all=%+v", next, got.Report.Events)
	}
	for _, ev := range got.Report.Events {
		if ev.Raw == "    orphan" && ev.Level == LevelError {
			t.Fatalf("缩小后不得继承旧续行：%+v", ev)
		}
	}
}

// openFileID 取已打开句柄上的文件身份。
// Windows 的 os.Stat 会把索引留到 SameFile 时再按路径打开；轮转后两条路径 Stat 会看起来像同一文件。
func openFileID(t *testing.T, path string) os.FileInfo {
	t.Helper()
	f, err := os.Open(path)
	if err != nil {
		t.Errorf("open: %v", err)
		return nil
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil {
		t.Errorf("fstat: %v", err)
		return nil
	}
	return info
}

// replacePathWithNewFile 把 path 改名让出，再在原路径创建另一个文件。
// 这是路径轮转，不是对原文件就地截断。
func replacePathWithNewFile(t *testing.T, path, body string) {
	t.Helper()
	before := openFileID(t, path)
	if before == nil {
		return
	}
	if err := os.Rename(path, path+".rotated"); err != nil {
		t.Errorf("轮转改名: %v", err)
		return
	}
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Errorf("写入新文件: %v", err)
		return
	}
	after := openFileID(t, path)
	if after == nil {
		return
	}
	if os.SameFile(before, after) {
		t.Errorf("替换后路径仍指向原文件")
	}
}

func assertRotatedPrefix(t *testing.T, got Outcome, dangling string) {
	t.Helper()
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	var prefix *Event
	sawOld := false
	for i := range got.Report.Events {
		ev := &got.Report.Events[i]
		if strings.Contains(ev.Raw, dangling) || strings.Contains(ev.Message, dangling) {
			t.Fatalf("旧文件未完成片段不得进入新文件：%+v", ev)
		}
		if ev.Message == "old" {
			sawOld = true
		}
		if ev.Message == "prefix" {
			prefix = ev
		}
	}
	if !sawOld {
		t.Fatalf("初始快照应保留：%+v", got.Report.Events)
	}
	if prefix == nil || prefix.Line != 1 || !strings.HasPrefix(prefix.Raw, "2026-01-02T00:00:01Z INFO prefix") {
		t.Fatalf("新文件前缀不得因旧偏移丢失：%+v", got.Report.Events)
	}
}

func TestFollowSameSizeReplaceKeepsPrefix(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	const (
		oldBody = "2026-01-02T00:00:00Z INFO old\nDANGLING"
		newLine = "2026-01-02T00:00:01Z INFO prefix\n"
	)
	if len(newLine) >= len(oldBody) {
		t.Fatalf("夹具：新行应短于旧文件 %d >= %d", len(newLine), len(oldBody))
	}
	newBody := newLine + strings.Repeat(".", len(oldBody)-len(newLine))
	if len(newBody) != len(oldBody) {
		t.Fatalf("同尺寸夹具 %d != %d", len(newBody), len(oldBody))
	}
	if err := os.WriteFile(p, []byte(oldBody), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	phase := 0
	ctl := FollowCtl{
		Idle: 30 * time.Millisecond,
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			defer mu.Unlock()
			if phase == 0 {
				phase = 1
				replacePathWithNewFile(t, p, newBody)
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	assertRotatedPrefix(t, got, "DANGLING")
}

func TestFollowLargerReplaceKeepsPrefix(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	const (
		oldBody = "2026-01-02T00:00:00Z INFO old\nHALF"
		newBody = "2026-01-02T00:00:01Z INFO prefix\n2026-01-02T00:00:02Z INFO tail\n"
	)
	if len(newBody) <= len(oldBody) {
		t.Fatalf("夹具：新文件应更大 %d <= %d", len(newBody), len(oldBody))
	}
	if err := os.WriteFile(p, []byte(oldBody), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	phase := 0
	ctl := FollowCtl{
		Idle: 30 * time.Millisecond,
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			defer mu.Unlock()
			if phase == 0 {
				phase = 1
				replacePathWithNewFile(t, p, newBody)
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	assertRotatedPrefix(t, got, "HALF")
	sawTail := false
	for _, ev := range got.Report.Events {
		if ev.Message == "tail" {
			sawTail = true
		}
	}
	if !sawTail {
		t.Fatalf("更大替换应读到新文件后续行：%+v", got.Report.Events)
	}
}

func TestFollowAppendDoesNotReorder(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.log")
	b := filepath.Join(dir, "b.log")
	if err := os.WriteFile(a, []byte("2026-01-02T00:00:02Z INFO a\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("2026-01-02T00:00:03Z INFO b\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	phase := 0
	ctl := FollowCtl{
		Idle: 30 * time.Millisecond,
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			defer mu.Unlock()
			if phase == 0 {
				phase = 1
				f, err := os.OpenFile(b, os.O_APPEND|os.O_WRONLY, 0)
				if err != nil {
					t.Errorf("open: %v", err)
				} else {
					_, _ = f.WriteString("2026-01-02T00:00:01Z INFO early\n")
					_ = f.Close()
				}
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{a, b}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil || len(got.Report.Events) != 3 {
		t.Fatalf("%+v", got)
	}
	if got.Report.Events[0].Message != "a" || got.Report.Events[1].Message != "b" || got.Report.Events[2].Message != "early" {
		t.Fatalf("追加不得重排：%+v", got.Report.Events)
	}
}

func TestFollowFilePartialRuneThenComplete(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	you := []byte("你")
	initial := append([]byte("2026-01-02T00:00:00Z INFO "), you[:2]...)
	if err := os.WriteFile(p, initial, 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	phase := 0
	ctl := FollowCtl{
		Idle: 30 * time.Millisecond,
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			mu.Lock()
			defer mu.Unlock()
			if phase == 0 {
				phase = 1
				f, err := os.OpenFile(p, os.O_APPEND|os.O_WRONLY, 0)
				if err != nil {
					t.Errorf("open: %v", err)
				} else {
					_, _ = f.Write(append(you[2:], '\n'))
					_ = f.Close()
				}
			}
			cur = cur.Add(d)
		},
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil || got.Report.Matched != 1 {
		t.Fatalf("%+v", got)
	}
	if got.Report.Events[0].Message != "你" {
		t.Fatalf("文件末尾半个字符应等后续字节：%+v", got.Report.Events[0])
	}
}

type chunkReader struct {
	parts [][]byte
	i     int
}

func (r *chunkReader) Read(p []byte) (int, error) {
	if r.i >= len(r.parts) {
		return 0, io.EOF
	}
	n := copy(p, r.parts[r.i])
	r.i++
	if n < len(r.parts[r.i-1]) {
		r.parts[r.i-1] = r.parts[r.i-1][n:]
		r.i--
	}
	return n, nil
}

func TestFollowStdinChunkBoundaries(t *testing.T) {
	bom := []byte{0xEF, 0xBB, 0xBF}
	you := []byte("你")
	line := []byte("2026-01-02T00:00:00Z INFO ")
	var parts [][]byte
	parts = append(parts, bom[:2], bom[2:])
	parts = append(parts, line, you[:2], append(you[2:], '\r'), []byte("\n"))
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	ctl := FollowCtl{
		Poll: time.Millisecond,
		Now:  func() time.Time { return cur },
		Sleep: func(time.Duration) {
			cur = cur.Add(time.Millisecond)
		},
	}
	got := ScanFollow([]string{"-"}, &chunkReader{parts: parts}, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil || len(got.Report.Events) != 1 {
		t.Fatalf("%+v", got)
	}
	ev := got.Report.Events[0]
	if ev.Message != "你" || ev.Line != 1 || ev.Raw != "2026-01-02T00:00:00Z INFO 你" {
		t.Fatalf("stdin 跨 Read：%+v", ev)
	}
}

func TestFollowStdinStopReleasesReaderGoroutine(t *testing.T) {
	block := make(chan struct{})
	var reads int
	var mu sync.Mutex
	r := &lockReader{after: 4, block: block, reads: &reads, mu: &mu}
	stop := make(chan struct{})
	close(stop)
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	done := make(chan Outcome, 1)
	go func() {
		done <- ScanFollow([]string{"-"}, r, Filter{}, FollowCtl{
			Stop:  stop,
			Poll:  time.Millisecond,
			Now:   func() time.Time { return cur },
			Sleep: func(time.Duration) {},
		})
	}()
	select {
	case o := <-done:
		if o.ExitCode != ExitOK {
			t.Fatalf("Stop 应为 0：%+v", o)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("Stop 未返回")
	}
	t.Cleanup(func() { close(block) })
	waitStdinReaderExit(t)
}

func TestJSONLBadRecordReleasesReader(t *testing.T) {
	r := io.MultiReader(strings.NewReader("null\n"), repeatRecordReader{})
	ctl := FollowCtl{Input: Input{Format: "jsonl", MessageField: "msg"}, Poll: time.Millisecond, Sleep: time.Sleep}
	got := ScanFollow([]string{"-"}, r, Filter{}, ctl)
	if got.ExitCode != ExitInvalidInput {
		t.Fatal(got)
	}
	waitStdinReaderExit(t)
}

// 持续提供合成输入，使未被停止的协程在填满发送队列后稳定复现阻塞。
type repeatRecordReader struct{}

func (repeatRecordReader) Read(p []byte) (int, error) { return copy(p, "{}\n"), nil }

func waitStdinReaderExit(t *testing.T) {
	t.Helper()
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		buf := make([]byte, 1<<20)
		n := runtime.Stack(buf, true)
		if !bytes.Contains(buf[:n], []byte("readStdinChunks")) {
			return
		}
		runtime.Gosched()
	}
	t.Fatal("Stop 后 stdin reader goroutine 仍存活")
}

type lockReader struct {
	after int
	block chan struct{}
	reads *int
	mu    *sync.Mutex
}

func (r *lockReader) Read(p []byte) (int, error) {
	r.mu.Lock()
	*r.reads++
	n := *r.reads
	r.mu.Unlock()
	if n > r.after {
		<-r.block
		return 0, io.EOF
	}
	p[0] = 'x'
	return 1, nil
}
