package core

import (
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"os/exec"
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
	MaxAttempts        int
	Delay              time.Duration
	Backoff            Strategy
	BackoffFactor      float64
	MaxDelay           time.Duration
	Jitter             bool
	Timeout            time.Duration
	TimeoutTotal       time.Duration
	RetryOnExit        []int
	FailOnExit         []int
	RetryOnStderr      *regexp.Regexp
	Argv               []string
	Stdin              io.Reader
	Stdout             io.Writer
	Stderr             io.Writer
	Environ            []string
	Observer           Observer
	Runner             Runner
	Sleep              SleepFunc
	RandFloat          func() float64 // nil 时 jitter 走全局随机；--seed 传入 NewJitterSource，不碰全局状态
	Now                func() time.Time
	Signals            <-chan os.Signal
	HistoryMemoryLimit int    // 仅I/O测试注入；0使用固定生产阈值1024。
	TempRoot           string // 仅任务私有临时文件根；空使用系统临时目录。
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
	report := NewRetryReport(opts.MaxAttempts, string(opts.Backoff), opts.HistoryMemoryLimit, opts.TempRoot)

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
	if err != nil && lookPathIsNotFound(err) {
		return Outcome{
			ExitCode: ExitNotFound,
			Err: &Error{
				Code:    CodeCommandNotFound,
				Message: fmt.Sprintf("executable not found: %s", opts.Argv[0]),
			},
		}
	}
	if err != nil && resolved == "" {
		// 路径已指向某个对象，但 LookPath 拒绝执行（Unix：不可执行或目录）。
		// 用调用方路径进入尝试循环，由 Start 失败得到 126（设计文档 §8.2）。
		resolved = opts.Argv[0]
	}

	delayCfg := DelayConfig{
		Base:      opts.Delay,
		Strategy:  opts.Backoff,
		Factor:    opts.BackoffFactor,
		MaxDelay:  opts.MaxDelay,
		Jitter:    opts.Jitter,
		RandFloat: opts.RandFloat,
	}
	// 每个决定重试的间隔只抽样一次，缓存完整分解。
	// 失败预告、sleep、verbose 与下一次 history.delay_before_ms 都读这一份，禁止再次 ComputeDelay。
	var queued DelayBreakdown
	var hasQueued bool

	finish := func(code int, e *Error) Outcome {
		// 子命令可能返回 0，但 stderr 或停止规则判定失败。只改外层状态，
		// 保留 AppendAttempt 写入的原始退出码和历史。
		if code == ExitOK && e != nil {
			code = 1
		}
		if report.AttemptsUsed == 0 {
			report.FinalExitCode = code
		}
		report.TotalDurationMs = DurationMs(now().Sub(start))
		return Outcome{Report: report, Err: e, ExitCode: code}
	}
	interrupted := func(code int) Outcome {
		return finish(code, &Error{
			Code:    CodeInterrupted,
			Message: fmt.Sprintf("已取消重试，已尝试 %d 次（退出码 %d）", report.AttemptsUsed, code),
		})
	}
	resourceFailure := func(err error) Outcome {
		_ = report.Close()
		return Outcome{ExitCode: 1, Err: &Error{Code: CodeResourceError, Message: fmt.Sprintf("无法完整保存重试历史，已停止后续尝试：%v", err)}}
	}

	for attempt := 1; attempt <= opts.MaxAttempts; attempt++ {
		var delayBefore time.Duration
		if hasQueued {
			bd := queued
			hasQueued = false
			delayBefore = bd.Actual
			if opts.Observer != nil {
				opts.Observer.VerboseBackoff(bd)
			}
			sig, serr := sleep(workCtx, delayBefore, opts.Signals)
			if sig != nil {
				return interrupted(ExitCodeForSignal(sig))
			}
			if serr != nil {
				if ctx.Err() != nil {
					return interrupted(ExitInterrupted)
				}
				if opts.Observer != nil {
					opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", report.AttemptsUsed))
				}
				return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, report.AttemptsUsed))
			}
		}

		if workCtx.Err() != nil {
			if ctx.Err() != nil {
				return interrupted(ExitInterrupted)
			}
			if opts.Observer != nil {
				opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", report.AttemptsUsed))
			}
			return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, report.AttemptsUsed))
		}

		attemptCtx, attemptCancel := context.WithCancel(workCtx)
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
			Timeout:     opts.Timeout,
		}
		res := runner.Run(attemptCtx, req)
		attemptCancel()
		dur := now().Sub(runStart)

		// Runner 将执行上下文结束记为超时。调用方取消与单次、全局计时器分开判定。
		canceledRun := res.TimedOut && ctx.Err() != nil
		if canceledRun {
			res.ExitCode, res.TimedOut = ExitInterrupted, false
		}
		// 启动前已收到信号或取消，没有子进程，也不应产生尝试记录。
		if (res.Signaled || canceledRun) && res.PID == 0 {
			return interrupted(res.ExitCode)
		}
		if opts.Observer != nil {
			opts.Observer.VerboseProcess(res.PID, attempt, opts.MaxAttempts)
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
		if err := report.AppendAttempt(rec); err != nil {
			return resourceFailure(err)
		}
		if res.Signaled {
			return interrupted(res.ExitCode)
		}

		// 全局超时：无论本次成功与否都结束（设计文档 §3.2）。
		if workCtx.Err() != nil && ctx.Err() == nil {
			if opts.Observer != nil {
				if rec.ExitCode == 0 && !res.StderrMatched {
					opts.Observer.AttemptSucceeded(attempt, opts.MaxAttempts)
				} else {
					opts.Observer.AttemptFailed(attempt, opts.MaxAttempts, exitCode, timedOut, false, 0)
				}
				opts.Observer.Info(fmt.Sprintf("total timeout exceeded after %d attempts", report.AttemptsUsed))
			}
			return finish(ExitTimeout, timeoutErr(opts.TimeoutTotal, report.AttemptsUsed))
		}
		if ctx.Err() != nil {
			return interrupted(ExitInterrupted)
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
			queued = ComputeDelay(attempt, delayCfg)
			hasQueued = true
			nextDelay = queued.Actual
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
			return finish(exitCode, &Error{
				Code:    CodeNotRetryable,
				Message: fmt.Sprintf("命令退出码 %d 不在 --retry-on-exit 指定的范围内，已停止重试", exitCode),
			})
		}
		if attempt == opts.MaxAttempts {
			message := fmt.Sprintf("%d attempts exhausted, last exit code: %d", opts.MaxAttempts, exitCode)
			if exitCode == ExitOK {
				message = fmt.Sprintf("已尝试 %d 次，最后一次命令退出码为 0，但标准错误仍命中 --retry-on-stderr", opts.MaxAttempts)
			}
			if res.StartErr != nil {
				message += "；" + res.StartErr.Error()
			}
			return finish(exitCode, &Error{
				Code:    CodeRetriesExhausted,
				Message: message,
			})
		}
	}

	last := 1
	if report.AttemptsUsed > 0 {
		last = report.FinalExitCode
	}
	return finish(last, &Error{
		Code:    CodeRetriesExhausted,
		Message: fmt.Sprintf("%d attempts exhausted, last exit code: %d", opts.MaxAttempts, last),
	})
}

// lookPathIsNotFound 为 true 时记 127 command_not_found，且不进入重试。
// exec.ErrNotFound 是 PATH 未命中；fs.ErrNotExist 是显式路径不存在。
// exec.ErrDot 维持既有处理：同样 127，不改用 LookPath 返回的路径。
// 其余错误（如 fs.ErrPermission、EACCES、EISDIR）返回 false，交给 Start。
func lookPathIsNotFound(err error) bool {
	return errors.Is(err, exec.ErrNotFound) || errors.Is(err, fs.ErrNotExist) || errors.Is(err, exec.ErrDot)
}

func timeoutErr(total time.Duration, used int) *Error {
	return &Error{
		Code:    CodeTimeout,
		Message: fmt.Sprintf("total timeout %s exceeded after %d attempts", total, used),
	}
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
