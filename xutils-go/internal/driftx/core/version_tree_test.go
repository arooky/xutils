package core

import (
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

// 快速父进程退出与父子都存活两种情况都必须受探测总时限约束。
func TestProbeDescendantDeadline(t *testing.T) {
	bin := buildVerprobe(t)
	for _, quick := range []bool{false, true} {
		t.Run(strconv.FormatBool(quick), func(t *testing.T) {
			pidfile := filepath.Join(t.TempDir(), "descendant.pid")
			args := []string{"-descendant", pidfile}
			if quick {
				args = append(args, "quick")
			}
			started := time.Now()
			result := ProbeToolVersion(bin, args, 600*time.Millisecond)
			elapsed := time.Since(started)
			raw, err := os.ReadFile(pidfile)
			if err != nil {
				t.Fatal(err)
			}
			pid, _ := strconv.Atoi(strings.TrimSpace(string(raw)))
			defer func() {
				if p, e := os.FindProcess(pid); e == nil {
					_ = p.Kill()
				}
			}()
			if elapsed > 2*time.Second {
				t.Errorf("探测600ms上限被子孙管道拖至%s", elapsed)
			}
			if !result.TimedOut {
				t.Errorf("持管道后代必须超时：%+v", result)
			}
			deadline := time.Now().Add(300 * time.Millisecond)
			for processStillRunning(pid) && time.Now().Before(deadline) {
				time.Sleep(10 * time.Millisecond)
			}
			if processStillRunning(pid) {
				t.Errorf("探测结束仍遗留子孙PID=%d", pid)
			}
		})
	}
}
