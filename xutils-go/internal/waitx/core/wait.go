package core

import (
	"context"
	"fmt"
	"os"
	"sync"
	"time"
)

// Observer 由 cli 注入，用于 stderr 进度；core 不写终端。
type Observer interface {
	Waiting(kind, target string, timeout, interval time.Duration)
	Probe(attempt int, kind, target, message string, ok bool)
	Verbose(msg string)
	Detail(msg string)
}

// SleepFunc 可注入的等待；nil 时使用可取消的真实睡眠。
type SleepFunc func(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error)

// Options 是等待循环的输入。
type Options struct {
	Kind         Kind
	Target       string
	Timeout      time.Duration
	Interval     time.Duration
	StableFor    time.Duration
	Once         bool
	Invert       bool
	Contains     string
	ExpectStatus []int
	Insecure     bool
	Method       string // GET 或 HEAD；空视为 GET
	Headers      []HTTPHeader
	BasicUser    string // --user 的用户名；空表示不加 Basic
	BasicPass    string // --user 的密码；不得写入报告或日志
	Observer     Observer
	Verbose      int
	Sleep        SleepFunc
	Now          func() time.Time
	Signals      <-chan os.Signal
	Probe        ProbeFunc
}

// Outcome 是一次 waitx 调度的结果。
type Outcome struct {
	Report   *WaitReport
	Err      *Error
	ExitCode int
	Signal   os.Signal
}

// Wait 执行探测循环（设计文档 §2.2）。
func Wait(ctx context.Context, opts Options) (result Outcome) {
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	sleep := opts.Sleep
	if sleep == nil {
		sleep = DefaultSleep
	}
	probe := opts.Probe
	if probe == nil {
		probe = realProbe(opts)
	}

	displayTarget := opts.Target
	if opts.Kind == KindHTTP {
		displayTarget = redactHTTPText(displayTarget)
	}
	start := now()
	report := &WaitReport{
		Kind:        string(opts.Kind),
		Target:      displayTarget,
		Once:        opts.Once,
		Invert:      opts.Invert,
		IntervalMs:  DurationMs(opts.Interval),
		StableForMs: TimeoutMsPtr(opts.StableFor),
		TimeoutMs:   TimeoutMsPtr(opts.Timeout),
	}

	base := ctx
	if !opts.Once && opts.Timeout > 0 {
		var cancelTo context.CancelFunc
		base, cancelTo = context.WithTimeout(ctx, opts.Timeout)
		defer cancelTo()
	}

	var mu sync.Mutex
	var gotSig os.Signal
	sigCtx, cancelSig := context.WithCancel(base)
	var signalDone chan struct{}
	if opts.Signals != nil {
		signalDone = make(chan struct{})
		go func() {
			defer close(signalDone)
			select {
			case sig := <-opts.Signals:
				mu.Lock()
				gotSig = sig
				mu.Unlock()
				cancelSig()
			case <-sigCtx.Done():
			}
		}()
	}
	takeSig := func() os.Signal {
		mu.Lock()
		defer mu.Unlock()
		return gotSig
	}
	// 阶段切换前等待旧监听器结束，避免它抢走执行阶段的第一次取消。
	defer func() {
		cancelSig()
		if signalDone != nil {
			<-signalDone
		}
		if sig := takeSig(); sig != nil && result.ExitCode == ExitOK {
			result.Signal = sig
			result.ExitCode = ExitCodeForSignal(sig)
			result.Err = nil
			if result.Report != nil {
				result.Report.Satisfied = false
			}
		}
	}()

	if opts.Observer != nil && !opts.Once {
		opts.Observer.Waiting(string(opts.Kind), displayTarget, opts.Timeout, opts.Interval)
	}

	finish := func(code int, e *Error, last ProbeResult, attempts int) Outcome {
		report.Attempts = attempts
		report.Satisfied = last.OK && e == nil && code == ExitOK
		if last.Message != "" {
			report.LastMessage = last.Message
		}
		report.ElapsedMs = DurationMs(now().Sub(start))
		return Outcome{Report: report, Err: e, ExitCode: code, Signal: takeSig()}
	}

	var last ProbeResult
	var stable stability
	attempts := 0
	for {
		if sig := takeSig(); sig != nil {
			return finish(ExitCodeForSignal(sig), nil, last, attempts)
		}
		if !opts.Once && opts.Timeout > 0 && now().Sub(start) >= opts.Timeout {
			msg := fmt.Sprintf("timeout after %s waiting for %s %s", opts.Timeout, opts.Kind, displayTarget)
			last.Message = nonempty(last.Message, "not ready")
			return finish(ExitTimeout, &Error{Code: CodeTimeout, Message: msg}, last, attempts)
		}

		remaining := time.Duration(0)
		if opts.Timeout > 0 {
			remaining = opts.Timeout - now().Sub(start)
			if remaining < 0 {
				remaining = 0
			}
		}
		pt := probeTimeout(opts, remaining)
		pctx, cancelProbe := context.WithTimeout(sigCtx, pt)
		last = applyInvert(opts, probe(pctx))
		if opts.StableFor > 0 {
			last = stable.sample(last, now(), opts.StableFor)
		}
		cancelProbe()
		attempts++
		if opts.Observer != nil {
			opts.Observer.Probe(attempts, string(opts.Kind), displayTarget, last.Message, last.OK)
			if opts.Verbose >= 1 && last.Verbose != "" {
				opts.Observer.Verbose(last.Verbose)
			}
			if opts.Verbose >= 2 && last.Detail != "" {
				opts.Observer.Detail(last.Detail)
			}
		}

		if sig := takeSig(); sig != nil {
			return finish(ExitCodeForSignal(sig), nil, last, attempts)
		}
		if opts.Kind == KindFile && !opts.Once && opts.Timeout > 0 && now().Sub(start) >= opts.Timeout {
			return finish(ExitTimeout, &Error{Code: CodeTimeout, Message: fmt.Sprintf("timeout after %s waiting for %s %s", opts.Timeout, opts.Kind, displayTarget)}, last, attempts)
		}
		if last.OK {
			return finish(ExitOK, nil, last, attempts)
		}
		if opts.Once {
			if last.PermError {
				return finish(ExitPermission, &Error{
					Code:    CodePermissionDenied,
					Message: fmt.Sprintf("%s %s permission denied", opts.Kind, displayTarget),
				}, last, attempts)
			}
			return finish(ExitNotReady, &Error{
				Code:    CodeNotReady,
				Message: fmt.Sprintf("%s %s not ready (%s)", opts.Kind, displayTarget, last.Message),
			}, last, attempts)
		}

		elapsed := now().Sub(start)
		if opts.Timeout > 0 && elapsed >= opts.Timeout {
			msg := fmt.Sprintf("timeout after %s waiting for %s %s", opts.Timeout, opts.Kind, displayTarget)
			return finish(ExitTimeout, &Error{Code: CodeTimeout, Message: msg}, last, attempts)
		}
		sleepDur := opts.Interval
		if opts.Timeout > 0 {
			remain := opts.Timeout - elapsed
			if remain <= 0 {
				msg := fmt.Sprintf("timeout after %s waiting for %s %s", opts.Timeout, opts.Kind, displayTarget)
				return finish(ExitTimeout, &Error{Code: CodeTimeout, Message: msg}, last, attempts)
			}
			if remain < sleepDur {
				sleepDur = remain
			}
		}
		sig, serr := sleep(sigCtx, sleepDur, nil)
		if sig != nil {
			return finish(ExitCodeForSignal(sig), nil, last, attempts)
		}
		if serr != nil {
			if s := takeSig(); s != nil {
				return finish(ExitCodeForSignal(s), nil, last, attempts)
			}
			if ctx.Err() != nil {
				return finish(ExitInterrupted, nil, last, attempts)
			}
			if opts.Timeout > 0 {
				msg := fmt.Sprintf("timeout after %s waiting for %s %s", opts.Timeout, opts.Kind, displayTarget)
				return finish(ExitTimeout, &Error{Code: CodeTimeout, Message: msg}, last, attempts)
			}
		}
	}
}

func probeTimeout(opts Options, remaining time.Duration) time.Duration {
	if opts.Once {
		if opts.Timeout > 0 {
			return opts.Timeout
		}
		return onceZeroProbeTimeout
	}
	limit := opts.Interval
	if opts.Timeout > 0 && remaining > 0 && remaining < limit {
		limit = remaining
	}
	if limit <= 0 {
		limit = opts.Interval
		if limit <= 0 {
			limit = time.Second
		}
	}
	return limit
}

// applyInvert 翻转正向探测结果（设计文档 §2.3.1）。权限失败不因 invert 变成功。
// file 无 --contains 时，0 字节普通文件视为条件为否。
func applyInvert(opts Options, r ProbeResult) ProbeResult {
	if !opts.Invert {
		return r
	}
	if r.PermError || r.incomplete {
		return r
	}
	if opts.Kind == KindFile && opts.Contains == "" && r.Empty {
		r.OK = true
		r.Message = "empty"
		return r
	}
	r.OK = !r.OK
	return r
}

func nonempty(s, fallback string) string {
	if s == "" {
		return fallback
	}
	return s
}

// DefaultSleep 等待 d，可被 ctx 或信号打断。
func DefaultSleep(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error) {
	if d <= 0 {
		select {
		case sig := <-sigs:
			return sig, nil
		default:
		}
		return nil, ctx.Err()
	}
	t := time.NewTimer(d)
	defer t.Stop()
	select {
	case <-t.C:
		return nil, nil
	case <-ctx.Done():
		return nil, ctx.Err()
	case sig := <-sigs:
		return sig, nil
	}
}
