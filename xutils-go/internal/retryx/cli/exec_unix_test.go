//go:build unix

package cli

import (
	"errors"
	"os/exec"
	"syscall"
	"testing"
	"time"
)

func TestExec_SIGINT(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)
	cmd := exec.Command(bin, "-n", "1", "--", h, "-hang")
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	time.Sleep(150 * time.Millisecond)
	if err := cmd.Process.Signal(syscall.SIGINT); err != nil {
		t.Fatalf("发 SIGINT：%v", err)
	}
	err := cmd.Wait()
	var ee *exec.ExitError
	if !errors.As(err, &ee) || ee.ExitCode() != 130 {
		t.Fatalf("SIGINT 期望退出码 130，err=%v", err)
	}
}
