package core

import (
	"context"
	"fmt"
	"io"
	"os"
	"regexp"
	"time"
)

// Observer 由 cli 注入，用于 stderr 进度与 -v 细节；core 不写终端。
type Observer interface {
	AttemptFailed(attempt, max, exitCode int, timedOut, willRetry bool, nextDelay time.Duration)
	AttemptSucceeded(attempt, max int)
	VerboseBackoff(d DelayBreakdown)
	VerboseProcess(pid, attempt, max int)
	Info(msg string)
}

// SleepFunc 可注入的等待；nil 时使用可取消的真实睡眠。
type SleepFunc func(ctx context.Context, d time.Duration, sigs <-chan os.Signal) (os.Signal, error)

// Options 是重试循环的输入。Argv 至少含命令名。
type Options struct {
	MaxAttempts   int
	Delay         time.Duration
	Backoff       Strategy
	BackoffFactor float64
	MaxDelay      time.Duration
	Jitter        bool
	Timeout       time.Duration
	TimeoutTotal  time.Duration
	RetryOnExit   []int
	FailOnExit    []int
	RetryOnStderr *regexp.Regexp
	Argv          []string
	Stdin         io.Reader
	Stdout        io.Writer
	Stderr        io.Writer
	Environ       []string
	Observer      Observer
	Runner        Runner
	Sleep         SleepFunc
	RandFloat     func() float64
	Now           func() time.Time
	Signals       <-chan os.Signal
}

// Outcome 是一次 retryx 调度的结果（双轨同源数据 + 进程退出码）。
type Outcome struct {
	Report   *RetryReport
	Err      *Error
	ExitCode int
}

// Retry 执行重试循环（设计文档 §8）。command_not_found 不进循环。
func Retry(ctx context.Context, opts Options) Outcome {
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	sleep := opts.Sleep
	if sleep == nil {
		sleep = DefaultSleep
	}
	runner := opts.Runner
	if runner == nil {
		runner = RealRunner{}
	}
	envBase := opts.Environ
	if envBase == nil {
		envBase = DefaultEnviron()
	}

	start := now()
	report := &RetryReport{
		AttemptsMax: opts.MaxAttempts,
		Backoff:     string(opts.Backoff),
		History:     make([]AttemptRecord, 0, opts.MaxAttempts),
	}

	workCtx := ctx
	var cancelTotal context.CancelFunc
	if opts.TimeoutTotal > 0 {
		workCtx, cancelTotal = context.WithTimeout(ctx, opts.TimeoutTotal)
		defer cancelTotal()
	}

	if len(opts.Argv) == 0 {
		return Outcome{ExitCode: ExitUsage, Err: &Error{Code: CodeUsageError, Message: "缺少要执行的命令"}}
	}

	resolved, err := runner.LookPath(opts.Argv[0])
	if err != nil {
		return Outcome{
			ExitCode: ExitNotFound,
			Err: &Error{
				Code:    CodeCommandNotFound,
				Message: fmt.Sprintf("executable not found: %s", opts.Argv[0]),
			},
		}
	}

	delayCfg := DelayConfig{
		Base:      opts.Delay,
		Strategy:  opts.Backoff,
		Factor:    opts.BackoffFactor,
		MaxDelay:  opts.MaxDelay,
		Jitter:    opts.Jitter,
		RandFloat: opts.RandFloat,
	}

	finish := func(code int, e *Error) Outcome {
		report.AttemptsUsed = len(report.History)
		if len(report.History) > 0 {
			report.FinalExitCode = report.History[len(report.History)-1].ExitCode
		} else {
			report.FinalExitCode = code
		}
		report.TotalDurationMs = DurationMs(now().Sub(start))
		return Outcome{Report: report, Err: e, ExitCode: code}
	}

	for attempt := 1; attempt <= opts.MaxAttempts; attempt++ {
		var delayBefore time.Duration
		if attempt > 1 {
			bd := ComputeDelay(attempt-1, delayCfg)
			delayBefore = bd.Actual
			if opts.Observer != nil {
				opts.Observer.VerboseBackoff(bd)
			}
			sig, serr := sleep(workCtx, delayBefore, opts.Signals)
			if sig != nil {
				return finish(ExitCodeForSignal(sig), nil)
			}
			if serr != nil {
				if ctx.Err() != nil {
					return finish(ExitInterrupted, nil)
				}
				if opts.Observer != nil {
					opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", len(report.History)))
				}
				return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, len(report.History)))
			}
		}

		if workCtx.Err() != nil {
			if ctx.Err() != nil {
				return finish(ExitInterrupted, nil)
			}
			if opts.Observer != nil {
				opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", len(report.History)))
			}
			return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, len(report.History)))
		}

		attemptCtx, attemptCancel := deriveAttemptCtx(workCtx, opts.Timeout)
		runStart := now()
		env := WithRetryEnv(envBase, attempt, opts.MaxAttempts)
		req := RunRequest{
			Path:        resolved,
			Args:        opts.Argv[1:],
			Env:         env,
			Stdin:       opts.Stdin,
			Stdout:      opts.Stdout,
			Stderr:      opts.Stderr,
			StderrMatch: opts.RetryOnStderr,
			Signals:     opts.Signals,
		}
		res := runner.Run(attemptCtx, req)
		attemptCancel()
		dur := now().Sub(runStart)

		if opts.Observer != nil {
			opts.Observer.VerboseProcess(res.PID, attempt, opts.MaxAttempts)
		}

		if res.Signaled {
			rec := AttemptRecord{
				Attempt:       attempt,
				ExitCode:      res.ExitCode,
				DurationMs:    DurationMs(dur),
				DelayBeforeMs: DurationMs(delayBefore),
				TimedOut:      false,
			}
			report.History = append(report.History, rec)
			return finish(res.ExitCode, nil)
		}

		exitCode := res.ExitCode
		timedOut := res.TimedOut
		if timedOut {
			exitCode = ExitTimeout
		}

		rec := AttemptRecord{
			Attempt:       attempt,
			ExitCode:      exitCode,
			DurationMs:    DurationMs(dur),
			DelayBeforeMs: DurationMs(delayBefore),
			TimedOut:      timedOut,
		}
		report.History = append(report.History, rec)

		// 全局超时：无论本次成功与否都结束（设计文档 §3.2）。
		if workCtx.Err() != nil && ctx.Err() == nil {
			if opts.Observer != nil {
				if rec.ExitCode == 0 && !res.StderrMatched {
					opts.Observer.AttemptSucceeded(attempt, opts.MaxAttempts)
				} else {
					opts.Observer.AttemptFailed(attempt, opts.MaxAttempts, exitCode, timedOut, false, 0)
				}
				opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", len(report.History)))
			}
			return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, len(report.History)))
		}
		if ctx.Err() != nil {
			return finish(ExitInterrupted, nil)
		}

		retry, failHit := ShouldRetry(exitCode, res.StderrMatched, opts.RetryOnExit, opts.FailOnExit)
		success := exitCode == 0 && !res.StderrMatched && !failHit
		if success {
			if opts.Observer != nil {
				opts.Observer.AttemptSucceeded(attempt, opts.MaxAttempts)
			}
			return finish(0, nil)
		}

		willRetry := retry && !failHit && attempt < opts.MaxAttempts
		var nextDelay time.Duration
		if willRetry {
			nextDelay = ComputeDelay(attempt, delayCfg).Actual
		}
		if opts.Observer != nil {
			opts.Observer.AttemptFailed(attempt, opts.MaxAttempts, exitCode, timedOut, willRetry, nextDelay)
		}

		if failHit {
			return finish(exitCode, &Error{
				Code:    CodeFailOnTriggered,
				Message: fmt.Sprintf("fail-on-exit triggered: %d", exitCode),
			})
		}
		if !retry {
			// 白名单未命中等「不再重试」：透传退出码，不标 retries_exhausted（次数未耗尽）。
			return finish(exitCode, nil)
		}
		if attempt == opts.MaxAttempts {
			return finish(exitCode, &Error{
				Code:    CodeRetriesExhausted,
				Message: fmt.Sprintf("%d attempts exhausted, last exit code: %d", opts.MaxAttempts, exitCode),
			})
		}
	}

	last := 1
	if len(report.History) > 0 {
		last = report.History[len(report.History)-1].ExitCode
	}
	return finish(last, &Error{
		Code:    CodeRetriesExhausted,
		Message: fmt.Sprintf("%d attempts exhausted, last exit code: %d", opts.MaxAttempts, last),
	})
}

func timeoutErr(total time.Duration, used int) *Error {
	return &Error{
		Code:    CodeTimeout,
		Message: fmt.Sprintf("total timeout %s exceeded after %d attempts", total, used),
	}
}

func deriveAttemptCtx(parent context.Context, perAttempt time.Duration) (context.Context, context.CancelFunc) {
	if perAttempt <= 0 {
		return context.WithCancel(parent)
	}
	if deadline, ok := parent.Deadline(); ok {
		remain := time.Until(deadline)
		if remain <= 0 {
			return context.WithCancel(parent)
		}
		if remain < perAttempt {
			// 剩余全局预算更紧，沿用 parent deadline，超时后由循环判定为 total timeout。
			return context.WithCancel(parent)
		}
	}
	return context.WithTimeout(parent, perAttempt)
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
