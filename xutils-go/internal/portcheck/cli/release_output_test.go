package cli

import (
	"bytes"
	"context"
	"os"
	"os/exec"
	"strings"
	"testing"
	"time"
)

func TestReleaseSingleOutputBrokenPipe(t *testing.T) {
	bin := buildPortcheck(t)
	for _, mode := range [][]string{{}, {"-q"}, {"--json"}} {
		for _, open := range []bool{false, true} {
			s := newReleaseServer(t, "tcp4", nil)
			addr := s.address
			if !open {
				addr = listenThenClose(t, "tcp4", "127.0.0.1:0")
			}
			runSingleBrokenPipe(t, bin, append(append([]string{}, mode...), addr), 1, "", nil)
			if open {
				s.expect(t, 1)
			} else {
				s.expect(t, 0)
			}
		}
	}
	for _, c := range []struct {
		args   []string
		want   int
		before string
	}{
		{[]string{"--help"}, 1, ""}, {[]string{"-V"}, 1, ""},
		{[]string{"--json", "--unknown"}, 2, "portcheck: 未知选项 --unknown\n运行 'portcheck --help' 查看用法。\n"},
		{[]string{"--json", "bad"}, 3, "portcheck: 错误：目标非法（需要 host:port 或 [ipv6]:port）：bad\n"},
		{[]string{"--json", "--timeout", "soon", "127.0.0.1:80"}, 3, "portcheck: 错误：--timeout 非法 duration：soon\n"},
	} {
		runSingleBrokenPipe(t, bin, c.args, c.want, c.before, nil)
	}
}

func TestReleaseSingleOutputGatedPipe(t *testing.T) {
	bin := buildPortcheck(t)
	for _, mode := range [][]string{{}, {"-q"}, {"--json"}} {
		ready, gate := make(chan struct{}), make(chan struct{})
		s := newReleaseServer(t, "udp4", func(_ int) (bool, []byte) {
			close(ready)
			<-gate
			return true, nil
		})
		args := append(append([]string{"--udp", "--timeout", "5s"}, mode...), s.address)
		runSingleBrokenPipe(t, bin, args, 1, "", func(r *os.File) {
			defer close(gate)
			select {
			case <-ready:
			case <-time.After(5 * time.Second):
				t.Error("未收到 UDP 探测包")
			}
			_ = r.Close()
		})
		s.expect(t, 1)
	}
}

func runSingleBrokenPipe(t *testing.T, bin string, args []string, want int, before string, gate func(*os.File)) {
	t.Helper()
	r, w, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	defer r.Close()
	defer w.Close()
	if gate == nil {
		_ = r.Close()
	}
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, bin, args...)
	var diag bytes.Buffer
	cmd.Stdout, cmd.Stderr = w, &diag
	start := time.Now()
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	if gate != nil {
		gate(r)
	}
	err = cmd.Wait()
	elapsed, ctxErr := time.Since(start), ctx.Err()
	exit := cmd.ProcessState.ExitCode()
	releaseEvidence(t, args, nil, nil, diag.Bytes(), exit, elapsed)
	if ctxErr != nil {
		t.Fatal(ctxErr)
	}
	assertSinglePipeResult(t, err, diag.String(), want, before)
}

func TestReleaseRepresentativeTasks(t *testing.T) {
	bin := buildPortcheck(t)
	s := newReleaseServer(t, "tcp4", nil)
	closed := listenThenClose(t, "tcp4", "127.0.0.1:0")
	for _, mode := range [][]string{{}, {"-q"}, {"--json"}} {
		for _, c := range []struct {
			addr, state string
			want        int
		}{{s.address, "open", 0}, {closed, "refused", 1}} {
			out, diag := releaseRun(t, bin, append(append([]string{}, mode...), c.addr), nil, c.want)
			if diag != "" {
				t.Fatal(diag)
			}
			if containsArg(mode, "--json") {
				e := releaseEnvelope(t, out)
				if e.Result == nil || e.Result.Status != c.state || e.Result.Target != c.addr || e.OK != (c.want == 0) || e.Result.Reachable != e.OK {
					t.Fatal(out)
				}
			} else if len(mode) != 0 {
				if out != c.state+"\n" {
					t.Fatal(out)
				}
			} else if !strings.HasPrefix(out, c.addr+"  "+c.state+"  ") {
				t.Fatal(out)
			}
		}
		out, _ := releaseRun(t, bin, append(append([]string{}, mode...), "-"), []byte(s.address+"\n"+closed+"\n"+s.address+"\n"), 1)
		lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
		if len(lines) != 3 {
			t.Fatal(out)
		}
		for i, state := range []string{"open", "refused", "open"} {
			if containsArg(mode, "--json") {
				e := releaseEnvelope(t, lines[i])
				if e.Result == nil || e.Result.Status != state || e.Result.Reachable != (state == "open") {
					t.Fatal(out)
				}
			} else if len(mode) != 0 {
				if lines[i] != state {
					t.Fatal(out)
				}
			} else if !strings.Contains(lines[i], "  "+state+" ") {
				t.Fatal(out)
			}
		}
	}
	s.expect(t, 9)
}

func runReleaseDiagnosticFailure(t *testing.T, failing func() *os.File) {
	t.Helper()
	bin := buildPortcheck(t)
	s := newReleaseServer(t, "tcp4", nil)
	for _, batch := range []bool{false, true} {
		for _, both := range []bool{false, true} {
			f := failing()
			args := []string{"-vv", "--no-color", s.address}
			input := ""
			if batch {
				args[2] = "-"
				input = s.address + "\n" + s.address + "\n"
			}
			ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
			cmd := exec.CommandContext(ctx, bin, args...)
			var out bytes.Buffer
			cmd.Stdin, cmd.Stdout, cmd.Stderr = strings.NewReader(input), &out, f
			if both {
				cmd.Stdout = f
			}
			start := time.Now()
			err := cmd.Run()
			elapsed, ctxErr := time.Since(start), ctx.Err()
			cancel()
			_ = f.Close()
			if cmd.ProcessState == nil {
				t.Fatal(err)
			}
			releaseEvidence(t, args, []byte(input), out.Bytes(), nil, cmd.ProcessState.ExitCode(), elapsed)
			if ctxErr != nil {
				t.Fatal(ctxErr)
			}
			if err == nil || cmd.ProcessState.ExitCode() != 1 {
				t.Errorf("batch=%v both=%v exit=%v out=%q", batch, both, err, out.String())
			}
			want := 1
			if batch {
				want = 2
			}
			if !both && strings.Count(out.String(), "  open  ") != want {
				t.Errorf("健康 stdout 结果丢失：%q", out.String())
			}
		}
	}
	s.expect(t, 5)
}

func TestReleaseSuccessHelpExamples(t *testing.T) {
	bin := buildPortcheck(t)
	help, _ := releaseRun(t, bin, []string{"--help"}, nil, 0)
	singleLine := "  portcheck 127.0.0.1:8080\n"
	batchLine := "  printf '127.0.0.1:8080\\n127.0.0.1:1\\n' | portcheck -\n"
	for _, line := range []string{singleLine, batchLine} {
		if !strings.Contains(help, line) {
			t.Fatalf("帮助缺示例：%s", line)
		}
	}
	s := newReleaseServer(t, "tcp4", nil)
	closed := listenThenClose(t, "tcp4", "127.0.0.1:0")
	singleArgs := strings.Fields(strings.ReplaceAll(singleLine, "127.0.0.1:8080", s.address))[1:]
	out, diag := releaseRun(t, bin, singleArgs, nil, 0)
	if diag != "" || !strings.HasPrefix(out, s.address+"  open  ") {
		t.Fatal(out, diag)
	}
	parts := strings.Split(strings.TrimSpace(batchLine), " | ")
	input := strings.TrimSuffix(strings.TrimPrefix(parts[0], "printf '"), "'")
	input = strings.NewReplacer("127.0.0.1:8080", s.address, "127.0.0.1:1", closed, "\\n", "\n").Replace(input)
	out, diag = releaseRun(t, bin, strings.Fields(parts[1])[1:], []byte(input), 1)
	lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
	if diag != "" || len(lines) != 2 || !strings.HasPrefix(lines[0], s.address) || !strings.Contains(lines[0], "  open ") || !strings.HasPrefix(lines[1], closed) || !strings.Contains(lines[1], "  refused ") {
		t.Fatal(out, diag)
	}
	s.expect(t, 2)
}
