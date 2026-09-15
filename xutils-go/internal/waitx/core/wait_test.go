package core

import (
	"context"
	"os"
	"testing"
	"time"
)

func TestWaitOnceSuccessThenStop(t *testing.T) {
	t.Parallel()
	now := time.Unix(1000, 0)
	out := Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   ".",
		Timeout:  30 * time.Second,
		Interval: time.Second,
		Once:     true,
		Now:      func() time.Time { return now },
		Sleep: func(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error) {
			t.Fatal("once 不应 sleep")
			return nil, nil
		},
		Probe: func(ctx context.Context) ProbeResult {
			return ProbeResult{OK: true, Message: "exists"}
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || !out.Report.Satisfied || out.Report.Attempts != 1 {
		t.Fatalf("outcome=%+v report=%+v", out, out.Report)
	}
	if out.Report.Once != true || out.Report.Kind != "file" {
		t.Errorf("report 字段：%+v", out.Report)
	}
}

func TestWaitOnceNotReady(t *testing.T) {
	t.Parallel()
	out := Wait(context.Background(), Options{
		Kind:     KindTCP,
		Target:   "127.0.0.1:1",
		Timeout:  30 * time.Second,
		Interval: time.Second,
		Once:     true,
		Probe:    func(ctx context.Context) ProbeResult { return ProbeResult{OK: false, Message: "connection refused"} },
	})
	if out.ExitCode != ExitNotReady {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Err == nil || out.Err.Code != CodeNotReady {
		t.Fatalf("err=%v", out.Err)
	}
	if out.Report == nil || out.Report.Satisfied {
		t.Fatalf("应保留未满足快照：%+v", out.Report)
	}
}

func TestWaitOncePermission(t *testing.T) {
	t.Parallel()
	out := Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   "secret",
		Timeout:  30 * time.Second,
		Interval: time.Second,
		Once:     true,
		Probe: func(ctx context.Context) ProbeResult {
			return ProbeResult{OK: false, Message: "permission denied", PermError: true}
		},
	})
	if out.ExitCode != ExitPermission || out.Err == nil || out.Err.Code != CodePermissionDenied {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
}

func TestWaitTimeoutWithInjectedClock(t *testing.T) {
	t.Parallel()
	now := time.Unix(0, 0)
	var sleeps []time.Duration
	out := Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   "missing",
		Timeout:  3 * time.Second,
		Interval: time.Second,
		Now:      func() time.Time { return now },
		Sleep: func(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error) {
			sleeps = append(sleeps, d)
			now = now.Add(d)
			return nil, nil
		},
		Probe: func(ctx context.Context) ProbeResult {
			return ProbeResult{OK: false, Message: "not found"}
		},
	})
	if out.ExitCode != ExitTimeout {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("err=%v", out.Err)
	}
	if out.Report == nil || out.Report.Satisfied || out.Report.Attempts < 2 {
		t.Fatalf("report=%+v sleeps=%v", out.Report, sleeps)
	}
	if out.Report.TimeoutMs == nil {
		t.Fatal("timeout_ms 不应为 null")
	}
}

func TestWaitSucceedsAfterRetries(t *testing.T) {
	t.Parallel()
	now := time.Unix(0, 0)
	n := 0
	out := Wait(context.Background(), Options{
		Kind:     KindTCP,
		Target:   "127.0.0.1:9",
		Timeout:  10 * time.Second,
		Interval: time.Second,
		Now:      func() time.Time { return now },
		Sleep: func(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error) {
			now = now.Add(d)
			return nil, nil
		},
		Probe: func(ctx context.Context) ProbeResult {
			n++
			if n < 3 {
				return ProbeResult{OK: false, Message: "connection refused"}
			}
			return ProbeResult{OK: true, Message: "connected"}
		},
	})
	if out.ExitCode != ExitOK || n != 3 || out.Report.Attempts != 3 {
		t.Fatalf("exit=%d n=%d report=%+v", out.ExitCode, n, out.Report)
	}
}

func TestWaitUnlimitedTimeoutMsNull(t *testing.T) {
	t.Parallel()
	out := Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   ".",
		Timeout:  0,
		Interval: time.Second,
		Once:     true,
		Probe:    func(ctx context.Context) ProbeResult { return ProbeResult{OK: true, Message: "exists"} },
	})
	if out.Report == nil || out.Report.TimeoutMs != nil {
		t.Fatalf("timeout 0 时 timeout_ms 应为 null：%+v", out.Report)
	}
}

func TestProbeTimeoutOnceZero(t *testing.T) {
	t.Parallel()
	got := probeTimeout(Options{Once: true, Timeout: 0, Interval: time.Second}, 0)
	if got != onceZeroProbeTimeout {
		t.Fatalf("once+timeout0 探测超时应为 5s，得到 %s", got)
	}
	got = probeTimeout(Options{Once: true, Timeout: 30 * time.Second}, 0)
	if got != 30*time.Second {
		t.Fatalf("once+timeout 应取 timeout，得到 %s", got)
	}
}
