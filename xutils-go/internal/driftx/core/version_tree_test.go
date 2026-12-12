package core

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

// 快速父进程退出与父子都存活两种情况都必须受探测总时限约束。
func TestProbeDescendantDeadline(t *testing.T) {
	bin := buildVerprobe(t)
	// 先验证新编译的夹具能启动，首次载入与下方600ms的父子进程超时场景分开。
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	ready := exec.CommandContext(ctx, bin, "--version")
	ready.Env = cleanSubprocessEnv()
	if raw, err := ready.CombinedOutput(); err != nil || strings.TrimSpace(string(raw)) != "fixture 1.2.3" {
		t.Fatalf("版本探测夹具未就绪：%v %q", err, raw)
	}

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
				t.Fatalf("读取后代PID失败：%v，探测耗时 %s，结果 %+v", err, elapsed, result)
			}
			pid, err := strconv.Atoi(strings.TrimSpace(string(raw)))
			if err != nil || pid <= 0 {
				t.Fatalf("无效后代PID：%q", raw)
			}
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
