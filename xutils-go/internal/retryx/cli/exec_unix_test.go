//go:build unix

package cli

import (
	"bytes"
	"errors"
	"os/exec"
	"path/filepath"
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

// SIGTERM 与 SIGINT 分别实跑；仅向本测试创建的 retryx 发信号。
func TestExec_SIGTERMProcessTree(t *testing.T) {
	bin, h := buildRetryx(t), buildHelper(t)
	file := filepath.Join(t.TempDir(), "pids")
	cmd := exec.Command(bin, "--json", "-n", "3", "--", h, "-spawn-hang", "-pidfile", file)
	var out, errb bytes.Buffer
	cmd.Stdout, cmd.Stderr = &out, &errb
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	parent, child, done := waitReady(t, cmd, file, &errb)
	if err := cmd.Process.Signal(syscall.SIGTERM); err != nil {
		t.Fatal(err)
	}
	if code := waitCmd(t, cmd, done, 5*time.Second); code != 143 {
		t.Fatalf("SIGTERM exit=%d stderr=%s", code, errb.String())
	}
	env := decodeEnvelope(t, out.Bytes())
	if env.OK || env.Result.AttemptsUsed != 1 || env.Result.FinalExitCode != 143 {
		t.Fatalf("取消不重试：%+v", env)
	}
	waitDead(t, parent, child)
}
