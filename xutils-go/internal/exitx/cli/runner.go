package cli

import (
	"errors"
	"io"
	"os/exec"
)

// Runner 抽象 LookPath 与 spawn（设计文档 §2.1.3）。子进程是 I/O，测试可注入。
type Runner interface {
	LookPath(file string) (string, error)
	Run(path string, args []string, stdin io.Reader, stdout, stderr io.Writer) (exitCode int, startErr error)
}

// RealRunner 使用 os/exec，不经 shell。
type RealRunner struct{}

func (RealRunner) LookPath(file string) (string, error) {
	return exec.LookPath(file)
}

func (RealRunner) Run(path string, args []string, stdin io.Reader, stdout, stderr io.Writer) (int, error) {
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
		return 0, nil
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return ee.ExitCode(), nil
	}
	return 0, err
}
