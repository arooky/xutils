package core

import (
	"context"
	"io/fs"
	"os"
	"os/exec"
	"testing"
	"time"
)

type seqRunner struct {
	lookErr error
	path    string
	results []RunResult
	i       int
	runs    int
	paths   []string
	envs    [][]string
	block   bool
}

func (s *seqRunner) LookPath(file string) (string, error) {
	if s.lookErr != nil {
		return s.path, s.lookErr
	}
	if s.path != "" {
		return s.path, nil
	}
	return file, nil
}

func (s *seqRunner) Run(ctx context.Context, req RunRequest) RunResult {
	s.runs++
	s.paths = append(s.paths, req.Path)
	s.envs = append(s.envs, append([]string{}, req.Env...))
	if s.block {
		<-ctx.Done()
		return RunResult{ExitCode: ExitTimeout, TimedOut: true}
	}
	if s.i >= len(s.results) {
		return RunResult{ExitCode: 1}
	}
	r := s.results[s.i]
	s.i++
	return r
}

func noSleep(context.Context, time.Duration, <-chan os.Signal) (os.Signal, error) {
	return nil, nil
}

func TestRetry_LookPathNotFound(t *testing.T) {
	r := &seqRunner{lookErr: &exec.Error{Name: "no-such-retryx-cmd", Err: exec.ErrNotFound}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Argv:        []string{"no-such-retryx-cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeCommandNotFound {
		t.Fatalf("期望 127/command_not_found，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report != nil {
		t.Fatal("未进入循环时 report 应为 nil")
	}
	if r.runs != 0 {
		t.Fatalf("PATH 未命中不得进入尝试，runs=%d", r.runs)
	}
}

func TestRetry_LookPathExplicitMissing(t *testing.T) {
	r := &seqRunner{lookErr: &exec.Error{Name: "missing", Err: &fs.PathError{Op: "stat", Path: "missing", Err: fs.ErrNotExist}}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Argv:        []string{"./missing"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeCommandNotFound || out.Report != nil || r.runs != 0 {
		t.Fatalf("显式路径不存在应为 127 且不重试：exit=%d err=%v report=%v runs=%d", out.ExitCode, out.Err, out.Report, r.runs)
	}
}

func TestRetry_LookPathErrDotUnchanged(t *testing.T) {
	r := &seqRunner{
		lookErr: &exec.Error{Name: "cmd", Err: exec.ErrDot},
		path:    "should-not-run",
	}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeCommandNotFound || out.Report != nil || r.runs != 0 {
		t.Fatalf("ErrDot 应维持 127 且不执行返回路径：exit=%d err=%v report=%v runs=%d paths=%v", out.ExitCode, out.Err, out.Report, r.runs, r.paths)
	}
}

func TestRetry_LookPathOtherErrorEntersAttempt(t *testing.T) {
	r := &seqRunner{
		lookErr: &exec.Error{Name: "./not-exec", Err: fs.ErrPermission},
		results: []RunResult{{ExitCode: ExitStartFailed, StartErr: fs.ErrPermission}},
	}
	out := Retry(context.Background(), Options{
		MaxAttempts: 1,
		Argv:        []string{"./not-exec"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if r.runs != 1 || len(r.paths) != 1 || r.paths[0] != "./not-exec" {
		t.Fatalf("其余 LookPath 错误应使用原路径进入一次尝试：runs=%d paths=%v", r.runs, r.paths)
	}
	if out.ExitCode != ExitStartFailed || out.Err == nil || out.Err.Code == CodeCommandNotFound {
		t.Fatalf("期望 126 且 error.code 不是 command_not_found：exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report == nil || out.Report.FinalExitCode != ExitStartFailed || out.Report.AttemptsUsed != 1 {
		t.Fatalf("应留下尝试记录：%+v", out.Report)
	}
}

func TestRetry_LookPathOtherErrorRetriesOn126(t *testing.T) {
	r := &seqRunner{
		lookErr: &exec.Error{Name: "./not-exec", Err: fs.ErrPermission},
		results: []RunResult{
			{ExitCode: ExitStartFailed},
			{ExitCode: ExitStartFailed},
		},
	}
	out := Retry(context.Background(), Options{
		MaxAttempts: 2,
		Delay:       time.Millisecond,
		Backoff:     BackoffConstant,
		RetryOnExit: []int{ExitStartFailed},
		Argv:        []string{"./not-exec"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if r.runs != 2 {
		t.Fatalf("--retry-on-exit 126 应重试，runs=%d", r.runs)
	}
	if out.ExitCode != ExitStartFailed || out.Err == nil || out.Err.Code != CodeRetriesExhausted {
		t.Fatalf("期望耗尽后透传 126：exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report == nil || out.Report.AttemptsUsed != 2 || len(out.Report.History) != 2 {
		t.Fatalf("history=%v", out.Report)
	}
}

func TestRetry_SucceedsOnSecond(t *testing.T) {
	r := &seqRunner{results: []RunResult{{ExitCode: 1}, {ExitCode: 0}}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Delay:       time.Millisecond,
		Backoff:     BackoffConstant,
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != 0 || out.Err != nil {
		t.Fatalf("期望成功：exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.AttemptsUsed != 2 || len(out.Report.History) != 2 {
		t.Fatalf("attempts=%d hist=%d", out.Report.AttemptsUsed, len(out.Report.History))
	}
	if out.Report.History[0].DelayBeforeMs != 0 {
		t.Errorf("首次 delay_before 应为 0")
	}
	if out.Report.History[1].DelayBeforeMs <= 0 {
		t.Errorf("第二次 delay_before 应 > 0，得到 %g", out.Report.History[1].DelayBeforeMs)
	}
	if !containsEnv(r.envs[0], "RETRYX_ATTEMPT=1") || !containsEnv(r.envs[1], "RETRYX_ATTEMPT=2") {
		t.Errorf("环境变量未注入：%v", r.envs)
	}
	if !containsEnv(r.envs[0], "RETRYX_MAX_ATTEMPTS=3") {
		t.Errorf("缺少 MAX：%v", r.envs[0])
	}
}

func TestRetry_Exhausted(t *testing.T) {
	r := &seqRunner{results: []RunResult{{ExitCode: 7}, {ExitCode: 7}, {ExitCode: 7}}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Delay:       time.Millisecond,
		Backoff:     BackoffConstant,
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != 7 || out.Err == nil || out.Err.Code != CodeRetriesExhausted {
		t.Fatalf("期望透传 7 / retries_exhausted，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.AttemptsUsed != 3 {
		t.Errorf("used=%d", out.Report.AttemptsUsed)
	}
}

func TestRetry_FailOnExit(t *testing.T) {
	r := &seqRunner{results: []RunResult{{ExitCode: 2}}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 5,
		FailOnExit:  []int{2},
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != 2 || out.Err == nil || out.Err.Code != CodeFailOnTriggered {
		t.Fatalf("期望 fail_on：exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.AttemptsUsed != 1 {
		t.Errorf("应立即停止，used=%d", out.Report.AttemptsUsed)
	}
}

func TestRetry_WhitelistMissStops(t *testing.T) {
	r := &seqRunner{results: []RunResult{{ExitCode: 3}}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 5,
		RetryOnExit: []int{1, 126},
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != 3 {
		t.Fatalf("应透传 3，得到 %d", out.ExitCode)
	}
	if out.Err == nil || out.Err.Code != CodeNotRetryable {
		t.Fatalf("未命中应报告 not_retryable，得到 %v", out.Err)
	}
	if out.Report.AttemptsUsed != 1 {
		t.Errorf("used=%d", out.Report.AttemptsUsed)
	}
}

func TestRetry_TotalTimeoutDuringDelay(t *testing.T) {
	r := &seqRunner{results: []RunResult{{ExitCode: 1}}}
	out := Retry(context.Background(), Options{
		MaxAttempts:  5,
		Delay:        5 * time.Second,
		TimeoutTotal: 80 * time.Millisecond,
		Backoff:      BackoffConstant,
		Argv:         []string{"cmd"},
		Runner:       r,
	})
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("期望 124/timeout，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report == nil || out.Report.AttemptsUsed != 1 {
		t.Fatalf("应在延迟阶段超时，report=%v", out.Report)
	}
}

func TestRetry_PerAttemptTimeoutThenRetry(t *testing.T) {
	r := &seqRunner{results: []RunResult{
		{ExitCode: ExitTimeout, TimedOut: true},
		{ExitCode: 0},
	}}
	out := Retry(context.Background(), Options{
		MaxAttempts: 3,
		Timeout:     50 * time.Millisecond,
		Delay:       time.Millisecond,
		Argv:        []string{"cmd"},
		Runner:      r,
		Sleep:       noSleep,
	})
	if out.ExitCode != 0 {
		t.Fatalf("单次超时后仍应能重试成功，exit=%d err=%v", out.ExitCode, out.Err)
	}
	if !out.Report.History[0].TimedOut || out.Report.History[0].ExitCode != 124 {
		t.Errorf("首次应标记 timed_out 且 exit 124：%+v", out.Report.History[0])
	}
}

func containsEnv(env []string, kv string) bool {
	for _, e := range env {
		if e == kv {
			return true
		}
	}
	return false
}
