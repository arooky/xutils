package core

import (
	"bufio"
	"context"
	"errors"
	"io"
	"os"
	"os/exec"
	"regexp"
	"strconv"
	"strings"
	"sync/atomic"
	"time"
)

// RunRequest 是一次子进程调用的输入。
type RunRequest struct {
	Path        string
	Args        []string
	Env         []string
	Stdin       io.Reader
	Stdout      io.Writer
	Stderr      io.Writer
	StderrMatch *regexp.Regexp
	Signals     <-chan os.Signal // nil 则不在本次 Run 中接收信号
	// Timeout 是单次尝试超时。RealRunner 在进程已挂入进程树并恢复执行后才开始计时。
	// 0 表示不另设单次超时；ctx 取消与更早的 deadline 仍然生效。
	Timeout time.Duration
}

// RunResult 是一次子进程调用的输出。
type RunResult struct {
	ExitCode      int
	TimedOut      bool
	StartErr      error
	PID           int
	StderrMatched bool
	Signaled      bool
	Signal        os.Signal
}

// Runner 抽象 LookPath 与执行，测试可注入假实现。
type Runner interface {
	LookPath(file string) (string, error)
	Run(ctx context.Context, req RunRequest) RunResult
}

// RealRunner 使用 os/exec 启动真实子进程。
type RealRunner struct{}

func (RealRunner) LookPath(file string) (string, error) {
	return exec.LookPath(file)
}

func (RealRunner) Run(ctx context.Context, req RunRequest) RunResult {
	cmd := exec.Command(req.Path, req.Args...)
	cmd.Env = req.Env
	cmd.Stdin = req.Stdin
	if req.Stdout != nil {
		cmd.Stdout = req.Stdout
	}
	prepareSysProcAttr(cmd)

	var matched atomic.Bool
	stderrDest := req.Stderr
	if stderrDest == nil {
		stderrDest = io.Discard
	}

	var pipeW *io.PipeWriter
	var scanDone chan struct{}
	if req.StderrMatch != nil {
		pr, pw := io.Pipe()
		pipeW = pw
		scanDone = make(chan struct{})
		go func() {
			defer close(scanDone)
			sc := bufio.NewScanner(pr)
			buf := make([]byte, 0, 64*1024)
			sc.Buffer(buf, 1024*1024)
			for sc.Scan() {
				if req.StderrMatch.MatchString(sc.Text()) {
					matched.Store(true)
				}
			}
		}()
		cmd.Stderr = io.MultiWriter(stderrDest, pw)
	} else {
		cmd.Stderr = stderrDest
	}

	if err := cmd.Start(); err != nil {
		if pipeW != nil {
			_ = pipeW.Close()
			<-scanDone
		}
		return RunResult{ExitCode: ExitStartFailed, StartErr: err}
	}
	attachProcessTree(cmd)
	defer releaseProcessTree(cmd)

	// 挂起加入进程树的时间不计入单次超时；计时从进程已恢复执行开始。
	runCtx, stopRun := context.WithCancel(ctx)
	defer stopRun()
	if req.Timeout > 0 {
		var cancelTimeout context.CancelFunc
		runCtx, cancelTimeout = context.WithTimeout(ctx, req.Timeout)
		defer cancelTimeout()
	}

	waitErr := make(chan error, 1)
	go func() { waitErr <- cmd.Wait() }()

	var timedOut bool
	var signaled bool
	var gotSig os.Signal
	var runErr error
	select {
	case runErr = <-waitErr:
	case <-runCtx.Done():
		timedOut = true
		killProcessTree(cmd)
		runErr = <-waitErr
	case sig := <-req.Signals:
		signaled = true
		gotSig = sig
		ForwardSignal(cmd, sig)
		runErr = <-waitErr
	}

	if pipeW != nil {
		_ = pipeW.Close()
		<-scanDone
	}

	result := RunResult{
		PID:           cmd.Process.Pid,
		StderrMatched: matched.Load(),
		TimedOut:      timedOut,
		Signaled:      signaled,
		Signal:        gotSig,
	}
	if signaled {
		result.ExitCode = ExitCodeForSignal(gotSig)
		return result
	}
	if timedOut {
		result.ExitCode = ExitTimeout
		return result
	}
	result.ExitCode = exitCodeFromErr(runErr)
	return result
}

func exitCodeFromErr(err error) int {
	if err == nil {
		return 0
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return ee.ExitCode()
	}
	return 1
}

// WithRetryEnv 在继承环境上覆盖 RETRYX_ATTEMPT / RETRYX_MAX_ATTEMPTS。
func WithRetryEnv(base []string, attempt, maxAttempts int) []string {
	out := make([]string, 0, len(base)+2)
	for _, e := range base {
		if strings.HasPrefix(e, "RETRYX_ATTEMPT=") || strings.HasPrefix(e, "RETRYX_MAX_ATTEMPTS=") {
			continue
		}
		out = append(out, e)
	}
	out = append(out, "RETRYX_ATTEMPT="+strconv.Itoa(attempt), "RETRYX_MAX_ATTEMPTS="+strconv.Itoa(maxAttempts))
	return out
}

// DefaultEnviron 返回 os.Environ()，供未注入环境时使用。
func DefaultEnviron() []string { return os.Environ() }
