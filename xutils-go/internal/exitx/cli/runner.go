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
		// 只交还 Go 的 ExitCode()。Unix 上进程被信号终止时该值为 -1，
		// 且此处不再保留 WaitStatus.Signaled()。契约只定义正常结束，
		// 因此不把 -1 改写成 Windows 位模式，也不合成 128+signal（§2.1.4）。
		return ee.ExitCode(), nil
	}
	return 0, err
}
