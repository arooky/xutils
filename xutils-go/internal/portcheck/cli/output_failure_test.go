package cli

import (
	"bytes"
	"context"
	"errors"
	"io"
	"net"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/core"
)

type outputFault struct {
	kind  string
	after int
	calls int
	bytes.Buffer
}

func (w *outputFault) Write(p []byte) (int, error) {
	w.calls++
	if w.calls <= w.after {
		return w.Buffer.Write(p)
	}
	n := 0
	if w.kind != "immediate" {
		n = len(p) / 2
		_, _ = w.Buffer.Write(p[:n])
	}
	if w.kind == "short" {
		return n, nil
	}
	return n, errors.New("controlled output failure")
}

func TestOutputFailureMatrix(t *testing.T) {
	for _, kind := range []string{"immediate", "partial", "short"} {
		for _, c := range []struct {
			name  string
			args  []string
			input string
			open  bool
			want  int
			dials int
		}{
			{"human open", []string{"a.test:1"}, "", true, 1, 1},
			{"quiet open", []string{"-q", "a.test:1"}, "", true, 1, 1},
			{"json open", []string{"--json", "a.test:1"}, "", true, 1, 1},
			{"human closed", []string{"a.test:1"}, "", false, 1, 1},
			{"quiet closed", []string{"-q", "a.test:1"}, "", false, 1, 1},
			{"json closed", []string{"--json", "a.test:1"}, "", false, 1, 1},
			{"help", []string{"--help"}, "", false, 1, 0},
			{"version", []string{"-V"}, "", false, 1, 0},
			{"missing args", []string{"--json"}, "", false, 2, 0},
			{"extra args", []string{"--json", "a", "1", "x"}, "", false, 2, 0},
			{"unknown flag", []string{"--json", "--unknown"}, "", false, 2, 0},
			{"missing value", []string{"--json", "--timeout"}, "", false, 2, 0},
			{"family conflict", []string{"--json", "--ipv4", "--ipv6", "a.test:1"}, "", false, 2, 0},
			{"zero timeout", []string{"--json", "--timeout", "0s", "a.test:1"}, "", false, 2, 0},
			{"invalid duration", []string{"--json", "--timeout", "soon", "a.test:1"}, "", false, 3, 0},
			{"invalid target", []string{"--json", "bad"}, "", false, 3, 0},
			{"batch human", []string{"-"}, "a.test:1\na.test:1\n", true, 1, 1},
			{"batch quiet", []string{"-q", "-"}, "a.test:1\na.test:1\n", true, 1, 1},
			{"batch json", []string{"--json", "-"}, "a.test:1\na.test:1\n", true, 1, 1},
			{"batch invalid target", []string{"--json", "-"}, "bad\n", false, 1, 0},
			{"batch invalid duration", []string{"--json", "--timeout", "soon", "-"}, "", false, 1, 0},
			{"batch zero timeout", []string{"--json", "--timeout", "0s", "-"}, "", false, 1, 0},
			{"batch unknown flag", []string{"--json", "--unknown", "-"}, "", false, 1, 0},
			{"batch missing value", []string{"--json", "-", "--timeout"}, "", false, 1, 0},
			{"batch family conflict", []string{"--json", "--ipv4", "--ipv6", "-"}, "", false, 1, 0},
			{"batch dash extra", []string{"--json", "-", "80"}, "", false, 1, 0},
		} {
			t.Run(kind+"/"+c.name, func(t *testing.T) {
				for _, both := range []bool{false, true} {
					w := &outputFault{kind: kind}
					var diag bytes.Buffer
					var stderr io.Writer = &diag
					badErr := &outputFault{kind: kind}
					if both {
						stderr = badErr
					}
					rec := &dialRecorder{open: map[string]bool{"a.test:1": c.open}}
					exit := run(c.args, w, stderr, strings.NewReader(c.input), false, deps{dial: rec.dial, now: stepClock()})
					if exit != c.want || rec.count() != c.dials || w.calls != 1 {
						t.Errorf("both=%v exit=%d want=%d dials=%d want=%d stdout calls=%d", both, exit, c.want, rec.count(), c.dials, w.calls)
					}
					if both {
						if badErr.calls != 1 {
							t.Errorf("stderr 首错后又写入：%d", badErr.calls)
						}
					} else if strings.Count(diag.String(), "输出错误（io_error）") != 1 {
						t.Errorf("诊断必须恰好一次：%q", diag.String())
					}
					if kind == "short" && !both && !strings.Contains(diag.String(), "short write") {
						t.Error("短写未按 io.ErrShortWrite 归因")
					}
				}
			})
		}
	}
}

func TestOutputDiagnosticFailure(t *testing.T) {
	for _, kind := range []string{"immediate", "partial", "short"} {
		for _, after := range []int{0, 1} {
			for _, batch := range []bool{false, true} {
				for _, open := range []bool{false, true} {
					w := &outputFault{kind: kind, after: after}
					var out bytes.Buffer
					rec := &dialRecorder{open: map[string]bool{"a.test:1": open}}
					args := []string{"-vv", "--no-color", "a.test:1"}
					input, wantDials := "", 1
					if batch {
						args[2] = "-"
						input = "a.test:1\na.test:1\n"
						wantDials = 2
					}
					exit := run(args, &out, w, strings.NewReader(input), false, deps{dial: rec.dial, now: stepClock()})
					if exit != 1 || w.calls != after+1 || rec.count() != wantDials || strings.Count(out.String(), "\n") != wantDials {
						t.Errorf("kind=%s after=%d batch=%v open=%v exit=%d stderr calls=%d dials=%d stdout=%q", kind, after, batch, open, exit, w.calls, rec.count(), out.String())
					}
				}
			}
		}
	}
	for _, args := range [][]string{{"--unknown"}, {"--json", "--unknown"}, {"bad"}, {"--json", "bad"}, {"-", "80"}, {"-"}} {
		w := &outputFault{kind: "short"}
		var out bytes.Buffer
		exit := run(args, &out, w, strings.NewReader("bad\n"), false, deps{})
		want := 3
		if containsArg(args, "--unknown") || len(args) == 2 && args[1] == "80" {
			want = 2
		}
		if exit != want || w.calls != 1 {
			t.Errorf("args=%v exit=%d want=%d stderr calls=%d", args, exit, want, w.calls)
		}
	}
}

func TestOutputShortBatchPreservesFirstLine(t *testing.T) {
	for _, mode := range [][]string{{}, {"-q"}, {"--json"}} {
		w := &outputFault{kind: "short", after: 1}
		var diag bytes.Buffer
		rec := &dialRecorder{open: map[string]bool{"a.test:1": true}}
		exit := run(append(mode, "-"), w, &diag, strings.NewReader("a.test:1\na.test:1\na.test:1\n"), false, deps{dial: rec.dial})
		if exit != 1 || w.calls != 2 || rec.count() != 2 || strings.Count(w.String(), "\n") != 1 || !strings.Contains(diag.String(), "short write") {
			t.Errorf("mode=%v exit=%d calls=%d dials=%d out=%q err=%q", mode, exit, w.calls, rec.count(), w.String(), diag.String())
		}
	}
}

func TestOutputFailureKeepsInterrupt(t *testing.T) {
	for _, batch := range []bool{false, true} {
		sigs := make(chan os.Signal, 1)
		rec := &dialRecorder{hook: func(ctx context.Context, _ int, _ string) (net.Conn, error, bool) {
			sigs <- os.Interrupt
			<-ctx.Done()
			return nil, ctx.Err(), true
		}}
		w := &outputFault{kind: "short"}
		args := []string{"a.test:1"}
		if batch {
			args[0] = "-"
		}
		exit := run(args, io.Discard, w, strings.NewReader("a.test:1\na.test:1\n"), false, deps{dial: rec.dial, signals: sigs})
		if exit != core.ExitInterrupted || rec.count() != 1 || w.calls != 1 {
			t.Errorf("batch=%v exit=%d dials=%d writes=%d", batch, exit, rec.count(), w.calls)
		}
	}
}
