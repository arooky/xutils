//go:build !unix

package cli

import (
	"errors"
	"os/exec"
	"strings"
	"testing"
)

func assertSinglePipeResult(t *testing.T, err error, diag string, want int, before string) {
	t.Helper()
	var ee *exec.ExitError
	if !errors.As(err, &ee) || ee.ExitCode() != want || !strings.HasPrefix(diag, before+"portcheck: 输出错误（io_error）：") || strings.Count(diag, "输出错误（io_error）") != 1 {
		t.Fatalf("exit=%v want=%d stderr=%q", err, want, diag)
	}
}
