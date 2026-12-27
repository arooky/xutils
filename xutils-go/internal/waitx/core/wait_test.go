package core

import (
	"context"
	"fmt"
	"io"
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

func TestWaitProbeDeadline(t *testing.T) {
	const limit = 2 * time.Second
	for _, kind := range []Kind{KindFile, KindTCP, KindHTTP, KindUDP, KindUnix, KindPid, KindName} {
		for _, invert := range []bool{false, true} {
			for _, offset := range []time.Duration{-1, 0, 1} {
				t.Run(fmt.Sprintf("%s/invert=%v/%s", kind, invert, offset), func(t *testing.T) {
					now := time.Unix(1000, 0)
					last := ProbeResult{OK: true, Message: "ready"}
					if invert {
						last = ProbeResult{Message: "not ready"}
						if kind == KindUDP || kind == KindHTTP || kind == KindTCP || kind == KindUnix {
							last.Message = "timeout"
						}
					}
					out := Wait(context.Background(), Options{
						Kind: kind, Target: "target", Invert: invert, Timeout: limit, Interval: limit,
						Now: func() time.Time { return now },
						Probe: func(context.Context) ProbeResult {
							now = now.Add(limit + offset)
							return last
						},
						Sleep: func(context.Context, time.Duration, <-chan os.Signal) (os.Signal, error) {
							t.Fatal("就绪或到期后不应再等待")
							return nil, nil
						},
					})
					ready := offset < 0
					if out.Report == nil || out.Report.Attempts != 1 || out.Report.LastMessage != last.Message ||
						out.Report.Satisfied != ready || out.Report.ElapsedMs != DurationMs(limit+offset) {
						t.Fatalf("exit=%d report=%+v", out.ExitCode, out.Report)
					}
					if ready {
						if out.ExitCode != ExitOK || out.Err != nil {
							t.Fatalf("截止前应就绪：%+v", out)
						}
					} else if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
						t.Fatalf("到期应超时：%+v", out)
					}
				})
			}
		}
	}
}

func TestWaitSignalAtDeadline(t *testing.T) {
	now := time.Unix(1000, 0)
	signals := make(chan os.Signal, 1)
	out := Wait(context.Background(), Options{
		Kind: KindUDP, Target: "target", Invert: true, Signals: signals,
		Timeout: time.Minute, Interval: time.Minute,
		Now: func() time.Time { return now },
		Probe: func(ctx context.Context) ProbeResult {
			signals <- os.Interrupt
			select {
			case <-ctx.Done():
			case <-time.After(2 * time.Second):
				t.Fatal("取消信号未送达")
			}
			now = now.Add(time.Minute)
			return ProbeResult{Message: "timeout"}
		},
	})
	if out.ExitCode != ExitInterrupted || out.Signal != os.Interrupt || out.Err != nil || out.Report == nil || out.Report.Satisfied {
		t.Fatalf("到期时已收到的信号应优先：%+v", out)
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

func TestApplyInvert(t *testing.T) {
	t.Parallel()
	fileOpts := Options{Kind: KindFile, Invert: true}
	got := applyInvert(fileOpts, ProbeResult{OK: false, Message: "not found"})
	if !got.OK || got.Message != "not found" {
		t.Fatalf("缺失文件 invert 应满足：%+v", got)
	}
	got = applyInvert(fileOpts, ProbeResult{OK: true, Message: "exists"})
	if got.OK {
		t.Fatalf("存在文件 invert 应不满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindFile, Invert: true, NonEmpty: true}, ProbeResult{Message: "empty"})
	if !got.OK || got.Message != "empty" {
		t.Fatalf("空文件 --non-empty --invert 应满足：%+v", got)
	}
	got = applyInvert(fileOpts, ProbeResult{OK: false, Message: "permission denied", PermError: true})
	if got.OK || !got.PermError {
		t.Fatalf("权限失败不因 invert 变成功：%+v", got)
	}
	got = applyInvert(Options{Kind: KindTCP, Invert: true}, ProbeResult{OK: false, Message: "connection refused"})
	if !got.OK {
		t.Fatalf("tcp 连不上 invert 应满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindHTTP, Invert: true}, ProbeResult{OK: true, Message: "status 200"})
	if got.OK {
		t.Fatalf("http 期望状态 invert 应不满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindPid, Invert: true}, ProbeResult{OK: true, Message: "not found"})
	if got.OK {
		t.Fatalf("pid 不存在 invert 应不满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindPid, Invert: true}, ProbeResult{OK: false, Message: "alive"})
	if !got.OK || got.Message != "alive" {
		t.Fatalf("pid 仍在 invert 应满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindName, Invert: true}, ProbeResult{OK: false, Message: "not found"})
	if !got.OK || got.Message != "not found" {
		t.Fatalf("name 零匹配 invert 应满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindName, Invert: true}, ProbeResult{OK: true, Message: "alive"})
	if got.OK {
		t.Fatalf("name 仍有命中 invert 应不满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindUDP, Invert: true}, ProbeResult{OK: false, Message: "timeout"})
	if !got.OK || got.Message != "timeout" {
		t.Fatalf("udp 无应答 invert 应满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindUDP, Invert: true}, ProbeResult{OK: true, Message: "replied"})
	if got.OK {
		t.Fatalf("udp 已应答 invert 应不满足：%+v", got)
	}
	got = applyInvert(Options{Kind: KindFile}, ProbeResult{OK: true, Message: "exists"})
	if !got.OK || got.Message != "exists" {
		t.Fatalf("无 invert 时空文件仍是正向存在：%+v", got)
	}
}

func TestWaitSignalDuringProbeDoesNotSpawn(t *testing.T) {
	for _, sig := range InterruptSignals() {
		for _, invert := range []bool{false, true} {
			for _, once := range []bool{false, true} {
				t.Run(fmt.Sprintf("%s/invert=%v/once=%v", sig, invert, once), func(t *testing.T) {
					signals := make(chan os.Signal, 1)
					out := Wait(context.Background(), Options{
						Kind: KindUDP, Target: "127.0.0.1:1", Timeout: 15 * time.Second,
						Interval: 10 * time.Second, Once: once, Invert: invert, Signals: signals,
						Probe: func(ctx context.Context) ProbeResult {
							signals <- sig
							select {
							case <-ctx.Done():
							case <-time.After(2 * time.Second):
								t.Fatal("信号没有取消探测")
							}
							return ProbeResult{Message: "timeout"}
						},
					})
					ran := false
					out = ExecAfterWait(context.Background(), nil, out, []string{"synthetic-command"}, fakeRunner{ran: &ran}, nil, io.Discard, io.Discard)
					if out.ExitCode != ExitCodeForSignal(sig) || out.Signal != sig || out.Report.Satisfied || ran {
						t.Fatalf("取消后不得成功或 spawn：exit=%d signal=%v report=%+v ran=%v", out.ExitCode, out.Signal, out.Report, ran)
					}
				})
			}
		}
	}
}

func TestWaitInvertOnce(t *testing.T) {
	t.Parallel()
	out := Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   "gone",
		Timeout:  30 * time.Second,
		Interval: time.Second,
		Once:     true,
		Invert:   true,
		Probe:    func(ctx context.Context) ProbeResult { return ProbeResult{OK: false, Message: "not found"} },
	})
	if out.ExitCode != ExitOK || out.Report == nil || !out.Report.Satisfied || !out.Report.Invert {
		t.Fatalf("outcome=%+v report=%+v", out, out.Report)
	}

	out = Wait(context.Background(), Options{
		Kind:     KindFile,
		Target:   ".",
		Timeout:  30 * time.Second,
		Interval: time.Second,
		Once:     true,
		Invert:   true,
		Probe:    func(ctx context.Context) ProbeResult { return ProbeResult{OK: true, Message: "exists"} },
	})
	if out.ExitCode != ExitNotReady || out.Report == nil || out.Report.Satisfied {
		t.Fatalf("存在路径 invert 应 1：exit=%d report=%+v", out.ExitCode, out.Report)
	}
}
