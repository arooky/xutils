//go:build unix

package cli

import (
	"os"
	"strconv"
	"strings"
	"syscall"
	"testing"
	"time"
)

func TestRun_ProcessGroupKill(t *testing.T) {
	h := buildHelper(t)
	pidFile := t.TempDir() + "/pids"
	start := time.Now()
	_, errb, exit := runCLI([]string{"-n", "1", "--timeout", "300ms", "--", h, "-spawn-hang", "-pidfile", pidFile})
	if time.Since(start) > 5*time.Second {
		t.Fatal("进程组终止过慢")
	}
	if exit != 124 {
		t.Fatalf("期望 124，得到 %d stderr=%s", exit, errb)
	}
	data, err := os.ReadFile(pidFile)
	if err != nil {
		t.Fatalf("读 pidfile：%v", err)
	}
	fields := strings.Fields(string(data))
	if len(fields) < 2 {
		t.Fatalf("pidfile 内容异常：%q", data)
	}
	parent, _ := strconv.Atoi(fields[0])
	child, _ := strconv.Atoi(fields[1])
	time.Sleep(50 * time.Millisecond)
	if procAlive(parent) {
		t.Errorf("父进程 %d 仍存活", parent)
	}
	if procAlive(child) {
		t.Errorf("子进程 %d 仍存活（进程组未杀净）", child)
	}
}

func procAlive(pid int) bool {
	p, err := os.FindProcess(pid)
	if err != nil {
		return false
	}
	return p.Signal(syscall.Signal(0)) == nil
}
