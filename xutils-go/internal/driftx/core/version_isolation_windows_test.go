//go:build windows

package core

import (
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
	"time"
)

func TestIsolationFailureStopsSuspendedProcessBeforeExecution(t *testing.T) {
	bin := buildVerprobe(t)
	marker := filepath.Join(t.TempDir(), "must-not-run")
	old := attachVersionTree
	defer func() { attachVersionTree = old }()
	pid := 0
	attachVersionTree = func(cmd *exec.Cmd) error { pid = cmd.Process.Pid; return errors.New("合成Job隔离失败") }
	r := ProbeToolVersion(bin, []string{"-touch", marker}, time.Second)
	if r.StartErr == "" || r.TimedOut {
		t.Fatalf("隔离失败状态=%+v", r)
	}
	if _, e := os.Stat(marker); !os.IsNotExist(e) {
		t.Fatal("隔离失败仍执行了目标")
	}
	if processStillRunning(pid) {
		t.Fatal("挂起进程未终止/回收")
	}
}
