//go:build unix

package cli

import (
	"errors"
	"os/exec"
	"syscall"
	"testing"
)

func assertSinglePipeResult(t *testing.T, err error, diag string, _ int, before string) {
	t.Helper()
	var ee *exec.ExitError
	if !errors.As(err, &ee) {
		t.Fatalf("应被 SIGPIPE 结束：%v stderr=%q", err, diag)
	}
	status, ok := ee.Sys().(syscall.WaitStatus)
	if !ok || !status.Signaled() || status.Signal() != syscall.SIGPIPE || diag != before {
		t.Fatalf("应保留单目标默认 SIGPIPE：%v stderr=%q", status, diag)
	}
}
