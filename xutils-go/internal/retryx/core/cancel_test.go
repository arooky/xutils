package core

import (
	"context"
	"os"
	"strings"
	"testing"
	"time"
)

func TestCancellationReport(t *testing.T) {
	for _, stage := range []string{"执行中信号", "间隔信号", "启动前取消", "间隔取消", "执行中取消"} {
		t.Run(stage, func(t *testing.T) {
			ctx, cancel := context.WithCancel(context.Background())
			defer cancel()
			runner := &seqRunner{results: []RunResult{{ExitCode: 7}}}
			opts := Options{MaxAttempts: 3, Argv: []string{"cmd"}, Runner: runner, Backoff: BackoffConstant}
			wantUsed, wantLast := 1, 7
			switch stage {
			case "执行中信号":
				wantLast = 130
				runner.results[0] = RunResult{Signaled: true, Signal: os.Interrupt, ExitCode: 130, PID: 123}
			case "间隔信号":
				opts.Sleep = func(context.Context, time.Duration, <-chan os.Signal) (os.Signal, error) {
					return os.Interrupt, nil
				}
			case "启动前取消":
				cancel()
				wantUsed, wantLast = 0, 130
			case "间隔取消":
				opts.Sleep = func(context.Context, time.Duration, <-chan os.Signal) (os.Signal, error) {
					cancel()
					return nil, ctx.Err()
				}
			case "执行中取消":
				opts.Runner = cancelRunner{cancel: cancel}
				wantLast = 130
			}

			out := Retry(ctx, opts)
			if out.ExitCode != 130 || out.Err == nil || out.Err.Code != "interrupted" || !strings.Contains(out.Err.Message, "取消") {
				t.Fatalf("取消退出 %d，错误对象 %+v", out.ExitCode, out.Err)
			}
			r := out.Report
			if r == nil || r.AttemptsUsed != wantUsed || r.FinalExitCode != wantLast || r.History == nil || len(r.History) != wantUsed {
				t.Fatalf("取消报告错误 %+v", r)
			}
			if wantUsed > 0 && (r.History[0].TimedOut || r.History[0].ExitCode != wantLast) {
				t.Fatalf("取消不应改写历史或误报超时 %+v", r.History)
			}
		})
	}
}

type cancelRunner struct {
	cancel context.CancelFunc
}

func (cancelRunner) LookPath(file string) (string, error) { return file, nil }

func (r cancelRunner) Run(ctx context.Context, _ RunRequest) RunResult {
	r.cancel()
	<-ctx.Done()
	return RunResult{ExitCode: ExitTimeout, TimedOut: true, PID: 123}
}
