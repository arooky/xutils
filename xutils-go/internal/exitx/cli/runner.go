package cli

import (
	"errors"
	"io"
	"os/exec"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

// ChildStatus 保留已启动进程的终止原因。只有 Signal 为空时 Code 才有效。
type ChildStatus struct {
	Code   int
	Signal *core.TerminationSignal
}

// Runner 抽象 LookPath 与 spawn（设计文档 §2.1.3）。子进程是 I/O，测试可注入。
type Runner interface {
	LookPath(file string) (string, error)
	Run(path string, args []string, stdin io.Reader, stdout, stderr io.Writer) (ChildStatus, error)
}

// RealRunner 使用 os/exec，不经 shell。
type RealRunner struct{}

func (RealRunner) LookPath(file string) (string, error) {
	return exec.LookPath(file)
}

func (RealRunner) Run(path string, args []string, stdin io.Reader, stdout, stderr io.Writer) (ChildStatus, error) {
	cmd := exec.Command(path, args...)
	cmd.Stdin = stdin
	if stdout != nil {
		cmd.Stdout = stdout
	}
	if stderr != nil {
		cmd.Stderr = stderr
	}
	err := cmd.Run()
	if err == nil {
		return ChildStatus{}, nil
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		if signal := childSignal(ee.ProcessState); signal != nil {
			return ChildStatus{Signal: signal}, nil
		}
		return ChildStatus{Code: ee.ExitCode()}, nil
	}
	return ChildStatus{}, err
}
