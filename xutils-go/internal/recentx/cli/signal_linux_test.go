//go:build linux

package cli

import (
	"bytes"
	"context"
	"github.com/xutils/xutils-go/internal/recentx/core"
	"syscall"
	"testing"
	"time"
)

func TestRealSignalExitCode(t *testing.T) {
	for _, tc := range []struct {
		sig  syscall.Signal
		code int
	}{{syscall.SIGINT, 130}, {syscall.SIGTERM, 143}} {
		t.Run(tc.sig.String(), func(t *testing.T) {
			var out, errb bytes.Buffer
			code := run([]string{t.TempDir()}, &out, &errb, false, func(ctx context.Context, _ core.ScanRequest) core.Outcome {
				// 进入scan意味着signal.Notify和接收goroutine已经装配；发送真实内核信号。
				if err := syscall.Kill(syscall.Getpid(), tc.sig); err != nil {
					t.Fatal(err)
				}
				select {
				case <-ctx.Done():
				case <-time.After(5 * time.Second):
					t.Fatal("真实信号没有取消扫描")
				}
				return core.Outcome{ExitCode: core.ExitInterrupted}
			})
			t.Logf("真实信号=%s exit=%d stdout=%q stderr=%q", tc.sig, code, out.String(), errb.String())
			if code != tc.code || out.Len() != 0 {
				t.Fatalf("预期退出%d，实际%d", tc.code, code)
			}
		})
	}
}
