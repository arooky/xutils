package core

import (
	"context"
	"io"
	"os"
	"testing"
)

func TestQueuedCancellationDoesNotResolveOrStartCommand(t *testing.T) {
	ran := false
	signals := make(chan os.Signal, 1)
	signals <- os.Interrupt
	out := ExecAfterWait(context.Background(), signals, sampleOK(), []string{"synthetic-command"}, fakeRunner{ran: &ran}, nil, io.Discard, io.Discard)
	if ran || out.ExitCode != 130 || out.Signal != os.Interrupt || out.Report.Exec != nil {
		t.Fatalf("已排队取消仍尝试启动：%+v ran=%v", out, ran)
	}
}

func TestProbeToExecCancellationBoundaryDoesNotLoseSignal(t *testing.T) {
	for i := 0; i < 200; i++ {
		signals := make(chan os.Signal, 1)
		ran := false
		out := Wait(context.Background(), Options{Kind: KindFile, Target: "synthetic", Once: true, Signals: signals, Probe: func(context.Context) ProbeResult { signals <- os.Interrupt; return ProbeResult{OK: true} }})
		out = ExecAfterWait(context.Background(), signals, out, []string{"synthetic-command"}, fakeRunner{ran: &ran}, nil, io.Discard, io.Discard)
		if ran || out.ExitCode != 130 {
			t.Fatalf("第%d次阶段切换丢失取消：%+v ran=%v", i, out, ran)
		}
	}
}
