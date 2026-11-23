package core

import (
	"bytes"
	"fmt"
	"io"
	"math/rand"
	"os"
	"path/filepath"
	"reflect"
	"runtime"
	"strings"
	"testing"
	"time"
)

type tinyReader struct {
	io.Reader
	step int
}

func (r tinyReader) Read(p []byte) (int, error) {
	if len(p) > r.step {
		p = p[:r.step]
	}
	return r.Reader.Read(p)
}

func TestStreamingScanMatchesWholeInputAndContext(t *testing.T) {
	rng := rand.New(rand.NewSource(20261123))
	lines := []string{"", "INFO hi", "ERROR hit", "  continuation \t", "中文", "2026-01-02T00:00:00+08:00 WARN 中", "\tstack"}
	for sample := 0; sample < 300; sample++ {
		var text strings.Builder
		if sample%3 == 0 {
			text.WriteString(utf8BOM)
		}
		for i := 0; i < rng.Intn(100)+1; i++ {
			text.WriteString(lines[rng.Intn(len(lines))])
			text.WriteString([]string{"\n", "\r\n", "\r"}[rng.Intn(3)])
		}
		body := text.String()
		loaded, _, err := Load("-", strings.NewReader(body))
		if err != nil {
			t.Fatal(err)
		}
		all, err := (Input{}).extractLoaded(loaded)
		if err != nil {
			t.Fatal(err)
		}
		for i := range all {
			all[i].Path = "-"
		}
		before, after := sample%5, sample%4
		window := Context{Before: &before, After: &after}
		filter := Filter{Contains: "hit", HasContains: true}
		want, n := SelectContext(all, filter, window)
		out := ScanFiles([]string{"-"}, []string{"-"}, tinyReader{strings.NewReader(body), 1 + sample%17}, filter, nil, window, Input{})
		if out.Err != nil || out.Report.Scanned != len(all) || out.Report.Matched != n || !reflect.DeepEqual(want, out.Report.Events) {
			t.Fatalf("sample=%d want=%+v actual=%+v", sample, want, out)
		}
	}
}

func TestStaticEncodingPriorityAndRecordBoundaries(t *testing.T) {
	input := Input{Format: "jsonl", MessageField: "msg", TimeField: "time", LevelField: "level"}
	for _, tc := range []struct{ body, code string }{
		{"bad json\n{\"msg\":\"ok\"}\n\xff", CodeInvalidEncoding},
		{"bad json\n\xff\n\x00", CodeBinaryFile},
		{"bad json\n", CodeInvalidRecord},
		{"{\"msg\":\"中\"}\r\n\r{\"msg\":\"last\"}", ""},
		{utf8BOM + "{\"msg\":\"ok\"}\n", ""},
		{utf8BOM + utf8BOM + "{\"msg\":\"ok\"}", CodeInvalidRecord},
	} {
		for step := 1; step < 9; step++ {
			out := ScanFiles([]string{"-"}, []string{"-"}, tinyReader{strings.NewReader(tc.body), step}, Filter{}, nil, Context{}, input)
			if tc.code == "" {
				if out.Err != nil {
					t.Fatalf("step=%d %v", step, out.Err)
				}
			} else if out.Err == nil || out.Err.Code != tc.code || out.Report != nil {
				t.Fatalf("step=%d want=%s got=%+v", step, tc.code, out)
			}
		}
	}
	long := "INFO " + strings.Repeat("中", 100000) + "\r\nERROR hit"
	out := ScanFiles([]string{"-"}, []string{"-"}, strings.NewReader(long), Filter{}, nil, Context{}, Input{})
	if out.Err != nil || out.Report.Scanned != 2 || len(out.Report.Events[0].Message) != 300000 {
		t.Fatalf("长记录不得被64KiB拒绝：%+v", out)
	}
	for count := 0; count < 5; count++ {
		body := strings.Repeat(utf8BOM, count) + "INFO 中"
		loaded, _, err := Load("-", strings.NewReader(body))
		if err != nil {
			t.Fatal(err)
		}
		want, err := (Input{}).extractLoaded(loaded)
		if err != nil {
			t.Fatal(err)
		}
		for i := range want {
			want[i].Path = "-"
		}
		actual := ScanFiles([]string{"-"}, []string{"-"}, tinyReader{strings.NewReader(body), 1}, Filter{}, nil, Context{}, Input{})
		if actual.Err != nil || !reflect.DeepEqual(want, actual.Report.Events) {
			t.Fatalf("文本BOM兼容变化：count=%d want=%+v got=%+v", count, want, actual)
		}
	}
}

type repeatedLogReader struct {
	remaining int
	pattern   []byte
	offset    int
	peak      uint64
}

func (r *repeatedLogReader) Read(p []byte) (int, error) {
	var mem runtime.MemStats
	runtime.ReadMemStats(&mem)
	if mem.HeapAlloc > r.peak {
		r.peak = mem.HeapAlloc
	}
	if r.remaining == 0 {
		return 0, io.EOF
	}
	n := len(p)
	if n > r.remaining {
		n = r.remaining
	}
	for i := 0; i < n; i++ {
		p[i] = r.pattern[r.offset]
		r.offset = (r.offset + 1) % len(r.pattern)
	}
	r.remaining -= n
	return n, nil
}

func TestLargeNoMatchStreamingKeepsLiveHeapBounded(t *testing.T) {
	for _, size := range []int{16 << 20, 64 << 20} {
		runtime.GC()
		var mem runtime.MemStats
		runtime.ReadMemStats(&mem)
		reader := &repeatedLogReader{remaining: size, pattern: []byte("INFO " + strings.Repeat("x", 122) + "\n")}
		out := ScanFiles([]string{"-"}, []string{"-"}, reader, Filter{Contains: "missing", HasContains: true}, nil, Context{}, Input{})
		if out.Err != nil || out.Report.Scanned != size/128 || len(out.Report.Events) != 0 {
			t.Fatalf("%+v", out)
		}
		growth := reader.peak - mem.HeapAlloc
		t.Logf("输入=%d，扫描=%d，无匹配，活跃heap增量峰值=%d", size, out.Report.Scanned, growth)
		if growth > 16<<20 {
			t.Fatalf("无匹配内存随总输入增长：%d", growth)
		}
	}
}

func TestEventStoreSpillMultiPassPreservesStableOrderAndFields(t *testing.T) {
	store := NewEventStore(true)
	store.budget = 512
	store.tempRoot = t.TempDir()
	defer store.Close()
	want := []Event{}
	for i := 150; i >= 0; i-- {
		stamp := fmt.Sprintf("stamp-%d", i)
		ev := Event{Structured: true, Path: fmt.Sprintf("%d.log", i%3), Line: i + 1, Timestamp: &stamp, Level: "info", Message: "中\n\t", Raw: "raw", Role: RoleContext, Instant: time.Unix(int64(i%7), 0).UTC(), HasTime: i%5 != 0, FileIndex: i % 3, Rank: 2}
		want = append(want, ev)
		if err := store.Add(ev); err != nil {
			t.Fatal(err)
		}
	}
	if store.flushedChunks <= mergeFanIn {
		t.Fatal("未强制触发多轮归并")
	}
	sortMatched(want)
	if err := store.Prepare(); err != nil {
		t.Fatal(err)
	}
	got := []Event{}
	if err := store.Replay(func(ev Event) error { got = append(got, ev); return nil }); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("溢写字段/顺序变化\nwant=%+v\ngot=%+v", want, got)
	}
	dir := store.dir
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(dir); !os.IsNotExist(err) {
		t.Fatalf("私有目录未回收：%v", err)
	}
}

func TestEventStoreSingleFileSpillAndFailureCleanup(t *testing.T) {
	s := NewEventStore(false)
	s.budget = 1
	s.tempRoot = t.TempDir()
	defer s.Close()
	for i := 3; i > 0; i-- {
		if err := s.Add(Event{Line: i, Message: fmt.Sprint(i)}); err != nil {
			t.Fatal(err)
		}
	}
	var got bytes.Buffer
	if err := s.Replay(func(ev Event) error { got.WriteString(ev.Message); return nil }); err != nil {
		t.Fatal(err)
	}
	if got.String() != "321" {
		t.Fatal("单文件不得重排")
	}
	bad := NewEventStore(true)
	bad.budget = 1
	bad.tempRoot = filepath.Join(t.TempDir(), "missing")
	if err := bad.Add(Event{}); err == nil || err.Code != CodeIOError {
		t.Fatalf("溢写失败未映射io_error：%v", err)
	}
	if err := bad.Close(); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(s.runs[0].path, []byte("broken"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := s.Replay(func(Event) error { return nil }); err == nil {
		t.Fatal("损坏段不得静默跳过")
	}
}
