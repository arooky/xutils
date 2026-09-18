package core

import (
	"context"
	"errors"
	"fmt"
	"io"
	"os/exec"
)

// RunRequest 是一次就绪后子进程调用的输入。
type RunRequest struct {
	Path   string
	Args   []string
	Stdin  io.Reader
	Stdout io.Writer
	Stderr io.Writer
}

// RunResult 是一次就绪后子进程调用的输出。
type RunResult struct {
	ExitCode int
	StartErr error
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
	cmd := exec.CommandContext(ctx, req.Path, req.Args...)
	cmd.Stdin = req.Stdin
	if req.Stdout != nil {
		cmd.Stdout = req.Stdout
	}
	if req.Stderr != nil {
		cmd.Stderr = req.Stderr
	}
	if err := cmd.Run(); err != nil {
		var ee *exec.ExitError
		if errors.As(err, &ee) {
			return RunResult{ExitCode: ee.ExitCode()}
		}
		return RunResult{ExitCode: ExitStartFailed, StartErr: err}
	}
	return RunResult{ExitCode: 0}
}

// ExecAfterWait 在探测成功后 LookPath + spawn（设计文档 §2.6）。
// 探测非 0 或 argv 为空时原样返回，不 spawn。
func ExecAfterWait(ctx context.Context, outcome Outcome, argv []string, runner Runner, stdin io.Reader, stdout, stderr io.Writer) Outcome {
	if outcome.ExitCode != ExitOK || len(argv) == 0 {
		return outcome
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
		Path:   resolved,
		Args:   argv[1:],
		Stdin:  stdin,
		Stdout: stdout,
		Stderr: stderr,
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
	if res.ExitCode != 0 {
		outcome.Err = &Error{
			Code:    CodeCommandFailed,
			Message: fmt.Sprintf("command exited %d", res.ExitCode),
		}
	}
	return outcome
}
