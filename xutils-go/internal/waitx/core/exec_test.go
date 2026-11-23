package core

import (
	"bytes"
	"context"
	"errors"
	"io"
	"testing"
)

type fakeRunner struct {
	lookErr  error
	startErr error
	exit     int
	ran      *bool
}

func (f fakeRunner) LookPath(file string) (string, error) {
	if f.lookErr != nil {
		return "", f.lookErr
	}
	return "/resolved/" + file, nil
}

func (f fakeRunner) Run(ctx context.Context, req RunRequest) RunResult {
	_ = ctx
	if f.ran != nil {
		*f.ran = true
	}
	if f.startErr != nil {
		return RunResult{ExitCode: ExitStartFailed, StartErr: f.startErr}
	}
	if req.Stdout != nil && f.exit == 0 {
		_, _ = io.WriteString(req.Stdout, "ok\n")
	}
	return RunResult{ExitCode: f.exit}
}

func sampleOK() Outcome {
	return Outcome{
		ExitCode: ExitOK,
		Report: &WaitReport{
			Kind:        "file",
			Target:      ".",
			Satisfied:   true,
			Once:        true,
			Attempts:    1,
			LastMessage: "exists",
		},
	}
}

func TestExecAfterWait_SkipWhenProbeFailed(t *testing.T) {
	ran := false
	out := ExecAfterWait(context.Background(), nil, Outcome{ExitCode: ExitNotReady, Report: &WaitReport{Satisfied: false}}, []string{"hostname"}, fakeRunner{ran: &ran}, nil, io.Discard, io.Discard)
	if ran {
		t.Fatal("探测失败不应 spawn")
	}
	if out.ExitCode != ExitNotReady {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report != nil && out.Report.Exec != nil {
		t.Fatal("探测失败不应带 exec")
	}
}

func TestExecAfterWait_SkipWhenNoArgv(t *testing.T) {
	ran := false
	out := ExecAfterWait(context.Background(), nil, sampleOK(), nil, fakeRunner{ran: &ran}, nil, io.Discard, io.Discard)
	if ran {
		t.Fatal("无 argv 不应 spawn")
	}
	if out.ExitCode != ExitOK || out.Report.Exec != nil {
		t.Fatalf("应保持 v0.1 成功：%+v", out)
	}
}

func TestExecAfterWait_NotFound(t *testing.T) {
	ran := false
	out := ExecAfterWait(context.Background(), nil, sampleOK(), []string{"no-such-waitx-bin"}, fakeRunner{lookErr: errors.New("not found"), ran: &ran}, nil, io.Discard, io.Discard)
	if ran {
		t.Fatal("LookPath 失败不应 Run")
	}
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeCommandNotFound {
		t.Fatalf("期望 127/command_not_found，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Exec == nil || out.Report.Exec.ExitCode != 127 || out.Report.Exec.Argv[0] != "no-such-waitx-bin" {
		t.Fatalf("exec=%+v", out.Report.Exec)
	}
	if !out.Report.Satisfied {
		t.Fatal("探测成功快照应保留")
	}
}

func TestExecAfterWait_StartFailed(t *testing.T) {
	out := ExecAfterWait(context.Background(), nil, sampleOK(), []string{"badbin"}, fakeRunner{startErr: errors.New("perm")}, nil, io.Discard, io.Discard)
	if out.ExitCode != ExitStartFailed || out.Err == nil || out.Err.Code != CodeCommandFailed {
		t.Fatalf("期望 126/command_failed，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Exec.ExitCode != 126 {
		t.Fatalf("exec.exit_code=%d", out.Report.Exec.ExitCode)
	}
}

func TestExecAfterWait_Passthrough(t *testing.T) {
	out := ExecAfterWait(context.Background(), nil, sampleOK(), []string{"tool", "-x"}, fakeRunner{exit: 7}, nil, io.Discard, io.Discard)
	if out.ExitCode != 7 || out.Err == nil || out.Err.Code != CodeCommandFailed {
		t.Fatalf("期望透传 7，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Exec.ExitCode != 7 {
		t.Fatalf("exec=%+v", out.Report.Exec)
	}
}

func TestExecAfterWait_Success(t *testing.T) {
	var buf bytes.Buffer
	out := ExecAfterWait(context.Background(), nil, sampleOK(), []string{"hostname"}, fakeRunner{exit: 0}, nil, &buf, io.Discard)
	if out.ExitCode != 0 || out.Err != nil {
		t.Fatalf("期望 0，得到 exit=%d err=%v", out.ExitCode, out.Err)
	}
	if buf.String() != "ok\n" {
		t.Fatalf("stdout=%q", buf.String())
	}
	if out.Report.Exec == nil || out.Report.Exec.ExitCode != 0 {
		t.Fatalf("exec=%+v", out.Report.Exec)
	}
}
