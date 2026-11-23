package core

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"time"
)

// RunRequest 是一次就绪后子进程调用的输入。
type RunRequest struct {
	Path    string
	Args    []string
	Stdin   io.Reader
	Stdout  io.Writer
	Stderr  io.Writer
	Signals <-chan os.Signal
}

// RunResult 是一次就绪后子进程调用的输出。
type RunResult struct {
	ExitCode int
	StartErr error
	Signal   os.Signal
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
	return runWithProcessTree(ctx, req, attachProcessTree)
}

// 隔离建立步骤可独立注入失败，验证失败时不会恢复未受管理的进程。
func runWithProcessTree(ctx context.Context, req RunRequest, attach func(*exec.Cmd) error) RunResult {
	if ctx.Err() != nil {
		return RunResult{ExitCode: ExitInterrupted, Signal: os.Interrupt}
	}
	select {
	case sig := <-req.Signals:
		return RunResult{ExitCode: ExitCodeForSignal(sig), Signal: sig}
	default:
	}
	cmd := exec.Command(req.Path, req.Args...)
	cmd.Stdin = req.Stdin
	if req.Stdout != nil {
		cmd.Stdout = req.Stdout
	}
	if req.Stderr != nil {
		cmd.Stderr = req.Stderr
	}
	prepareProcessTree(cmd)
	if err := cmd.Start(); err != nil {
		return RunResult{ExitCode: ExitStartFailed, StartErr: err}
	}
	if err := attach(cmd); err != nil {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		return RunResult{ExitCode: ExitStartFailed, StartErr: fmt.Errorf("无法安全管理子进程：%w", err)}
	}
	defer releaseProcessTree(cmd)
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	var runErr error
	select {
	case runErr = <-done:
	case <-ctx.Done():
		killProcessTree(cmd)
		<-done
		return RunResult{ExitCode: ExitInterrupted, Signal: os.Interrupt}
	case sig := <-req.Signals:
		forwardProcessSignal(cmd, sig)
		timer := time.NewTimer(time.Second)
		defer timer.Stop()
		finished := false
		select {
		case <-done:
			finished = true
		case <-timer.C:
		case <-ctx.Done():
		case <-req.Signals:
		}
		// 即使父已退出，也清理本任务进程组/Job中余下后代。
		killProcessTree(cmd)
		if !finished {
			<-done
		}
		return RunResult{ExitCode: ExitCodeForSignal(sig), Signal: sig}
	}
	if runErr != nil {
		var ee *exec.ExitError
		if errors.As(runErr, &ee) {
			return RunResult{ExitCode: ee.ExitCode()}
		}
		return RunResult{ExitCode: ExitStartFailed, StartErr: runErr}
	}
	return RunResult{ExitCode: 0}
}

// ExecAfterWait 在探测成功后 LookPath + spawn（设计文档 §2.6）。
// 探测非 0 或 argv 为空时原样返回，不 spawn。
func ExecAfterWait(ctx context.Context, signals <-chan os.Signal, outcome Outcome, argv []string, runner Runner, stdin io.Reader, stdout, stderr io.Writer) Outcome {
	if outcome.ExitCode != ExitOK || len(argv) == 0 {
		return outcome
	}
	select {
	case sig := <-signals:
		outcome.Signal = sig
		outcome.ExitCode = ExitCodeForSignal(sig)
		outcome.Err = nil
		return outcome
	default:
	}
	if runner == nil {
		runner = RealRunner{}
	}
	if outcome.Report == nil {
		outcome.Report = &WaitReport{}
	}

	execRep := &ExecReport{Argv: append([]string(nil), argv...)}
	outcome.Report.Exec = execRep

	resolved, err := runner.LookPath(argv[0])
	if err != nil {
		execRep.ExitCode = ExitNotFound
		outcome.ExitCode = ExitNotFound
		outcome.Err = &Error{
			Code:    CodeCommandNotFound,
			Message: fmt.Sprintf("executable not found: %s", argv[0]),
		}
		return outcome
	}

	res := runner.Run(ctx, RunRequest{
		Path:    resolved,
		Args:    argv[1:],
		Stdin:   stdin,
		Stdout:  stdout,
		Stderr:  stderr,
		Signals: signals,
	})
	if res.StartErr != nil {
		execRep.ExitCode = ExitStartFailed
		outcome.ExitCode = ExitStartFailed
		outcome.Err = &Error{
			Code:    CodeCommandFailed,
			Message: fmt.Sprintf("failed to start %s: %v", argv[0], res.StartErr),
		}
		return outcome
	}
	execRep.ExitCode = res.ExitCode
	outcome.ExitCode = res.ExitCode
	if res.Signal != nil {
		outcome.Signal = res.Signal
		outcome.Err = nil
		return outcome
	}
	if res.ExitCode != 0 {
		outcome.Err = &Error{
			Code:    CodeCommandFailed,
			Message: fmt.Sprintf("command exited %d", res.ExitCode),
		}
	}
	return outcome
}
