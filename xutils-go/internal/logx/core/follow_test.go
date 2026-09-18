package core

import (
	"bytes"
	"os"
	"path/filepath"
	"sync"
	"testing"
	"time"
)

func TestExtractorMatchesExtract(t *testing.T) {
	got := Extract(sampleLog)
	var x Extractor
	a, err := x.Push(sampleLog)
	if err != nil {
		t.Fatal(err)
	}
	b, err := x.Flush()
	if err != nil {
		t.Fatal(err)
	}
	all := append(a, b...)
	if len(all) != len(got) {
		t.Fatalf("len %d != %d", len(all), len(got))
	}
	for i := range got {
		if all[i].Message != got[i].Message || all[i].Line != got[i].Line || all[i].Level != got[i].Level {
			t.Fatalf("%d %+v vs %+v", i, all[i], got[i])
		}
	}
}

func TestScanFollowIdleEqualsScan(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "app.log")
	if err := os.WriteFile(p, []byte(sampleLog), 0o644); err != nil {
		t.Fatal(err)
	}
	want := Scan([]string{p}, nil, Filter{})
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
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
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil {
		t.Fatalf("%+v", got)
	}
	if got.Report.Matched != want.Report.Matched || got.Report.Scanned != want.Report.Scanned {
		t.Fatalf("follow=%+v scan=%+v", got.Report, want.Report)
	}
}

func TestScanFollowTimeout(t *testing.T) {
	p := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(p, []byte("2026-07-27T17:10:00Z INFO started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	ctl := FollowCtl{
		Timeout: 5 * time.Millisecond,
		Poll:    time.Millisecond,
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
	}
	got := ScanFollow([]string{p}, nil, Filter{}, ctl)
	if got.ExitCode != ExitTimeout || got.Err == nil || got.Err.Code != CodeTimeout {
		t.Fatalf("%+v", got)
	}
}

func TestScanFollowStdinReaderEOF(t *testing.T) {
	cur := time.Date(2026, 9, 18, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	ctl := FollowCtl{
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
	}
	in := bytes.NewReader([]byte("2026-07-27T17:10:00Z INFO hello\n"))
	got := ScanFollow([]string{"-"}, in, Filter{}, ctl)
	if got.ExitCode != ExitOK || got.Report == nil || got.Report.Matched != 1 {
		t.Fatalf("%+v", got)
	}
	if got.Report.Events[0].Message != "hello" || got.Report.Path != "-" {
		t.Fatalf("%+v", got.Report)
	}
}

func TestParsePositiveDuration(t *testing.T) {
	d, err := ParsePositiveDuration("500ms", "--idle-timeout")
	if err != nil || d != 500*time.Millisecond {
		t.Fatalf("%v %v", d, err)
	}
	if _, err := ParsePositiveDuration("0", "--timeout"); err == nil {
		t.Fatal("0 应非法")
	}
	if _, err := ParsePositiveDuration("10min", "--timeout"); err == nil {
		t.Fatal("10min 应非法")
	}
}
