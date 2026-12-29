package cli

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/portcheck/output"
)

// 所有业务网络仅为回环地址；记录对端实际收到的次数、字节及时间。
type releaseEvent struct {
	Target string
	Bytes  int
	At     time.Time
}
type releaseServer struct {
	address string
	mu      sync.Mutex
	events  []releaseEvent
	close   func()
	done    chan struct{}
}

func newReleaseServer(t *testing.T, network string, reply func(int) (bool, []byte)) *releaseServer {
	t.Helper()
	host := "127.0.0.1:0"
	if strings.HasSuffix(network, "6") {
		host = "[::1]:0"
	}
	s := &releaseServer{done: make(chan struct{})}
	record := func(n int) int {
		s.mu.Lock()
		defer s.mu.Unlock()
		s.events = append(s.events, releaseEvent{s.address, n, time.Now()})
		return len(s.events)
	}
	if strings.HasPrefix(network, "tcp") {
		ln, err := net.Listen(network, host)
		if err != nil {
			t.Fatal(err)
		}
		s.address = ln.Addr().String()
		s.close = func() { _ = ln.Close() }
		go func() {
			defer close(s.done)
			for {
				c, e := ln.Accept()
				if e != nil {
					return
				}
				_ = c.SetReadDeadline(time.Now().Add(3 * time.Second))
				b, _ := io.ReadAll(c)
				_ = c.Close()
				record(len(b))
			}
		}()
	} else {
		pc, err := net.ListenPacket(network, host)
		if err != nil {
			t.Fatal(err)
		}
		s.address = pc.LocalAddr().String()
		s.close = func() { _ = pc.Close() }
		go func() {
			defer close(s.done)
			b := make([]byte, 65536)
			for {
				n, a, e := pc.ReadFrom(b)
				if e != nil {
					return
				}
				k := record(n)
				if reply != nil {
					if yes, data := reply(k); yes {
						_, _ = pc.WriteTo(data, a)
					}
				}
			}
		}()
	}
	t.Cleanup(func() { s.close(); <-s.done })
	return s
}
func (s *releaseServer) snapshot() []releaseEvent {
	s.mu.Lock()
	defer s.mu.Unlock()
	return append([]releaseEvent(nil), s.events...)
}
func (s *releaseServer) expect(t *testing.T, n int) {
	t.Helper()
	deadline := time.Now().Add(time.Second)
	for len(s.snapshot()) < n && time.Now().Before(deadline) {
		time.Sleep(5 * time.Millisecond)
	}
	time.Sleep(30 * time.Millisecond)
	ev := s.snapshot()
	b, _ := json.Marshal(ev)
	t.Logf("监听器证据 target=%s events=%s", s.address, b)
	if len(ev) != n {
		t.Fatalf("实际探测=%d，期望=%d", len(ev), n)
	}
	for _, v := range ev {
		if v.Bytes != 0 {
			t.Fatalf("收到应用数据：%+v", v)
		}
	}
}

var releaseSeq atomic.Int64

// 进程结束时记录耗时，检查期限后再写日志和证据。
func releaseEvidence(t *testing.T, args []string, in, out, errb []byte, exit int, elapsed time.Duration) {
	t.Helper()
	meta := map[string]any{"测试": t.Name(), "参数": args, "stdin字节": len(in), "stdin_sha256": fmt.Sprintf("%x", sha256.Sum256(in)), "退出码": exit, "耗时毫秒": elapsed.Milliseconds(), "产物": os.Getenv("PORTCHECK_TEST_BINARY"), "提交": os.Getenv("PORTCHECK_TEST_SHA")}
	b, _ := json.Marshal(meta)
	t.Logf("进程证据 %s stdout=%q stderr=%q", b, out, errb)
	if dir := os.Getenv("PORTCHECK_EVIDENCE_DIR"); dir != "" {
		if e := os.MkdirAll(dir, 0700); e != nil {
			t.Fatal(e)
		}
		prefix := filepath.Join(dir, fmt.Sprintf("%04d", releaseSeq.Add(1)))
		for suffix, data := range map[string][]byte{".json": b, ".stdin": in, ".stdout": out, ".stderr": errb} {
			if e := os.WriteFile(prefix+suffix, data, 0600); e != nil {
				t.Fatal(e)
			}
		}
	}
}
func releaseRun(t *testing.T, bin string, args []string, in []byte, want int) (string, string) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, bin, args...)
	cmd.Stdin = bytes.NewReader(in)
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	start := time.Now()
	err := cmd.Run()
	exit := 0
	if err != nil {
		if ee, ok := err.(*exec.ExitError); ok {
			exit = ee.ExitCode()
		} else {
			t.Fatal(err)
		}
	}
	elapsed := time.Since(start)
	defer releaseEvidence(t, args, in, out.Bytes(), errb.Bytes(), exit, elapsed)
	if ctx.Err() != nil {
		t.Fatalf("进程超时：%v", ctx.Err())
	}
	if exit != want {
		t.Fatalf("exit=%d want=%d", exit, want)
	}
	return out.String(), errb.String()
}
func releaseEnvelope(t *testing.T, out string) output.Envelope {
	t.Helper()
	var e output.Envelope
	if err := json.Unmarshal([]byte(out), &e); err != nil {
		t.Fatal(err)
	}
	return e
}

func TestReleaseNetworkMatrix(t *testing.T) {
	bin := buildPortcheck(t)
	for _, proto := range []string{"tcp", "udp"} {
		for _, family := range []string{"4", "6"} {
			for _, forced := range []bool{false, true} {
				for _, two := range []bool{false, true} {
					name := fmt.Sprintf("%s%s/强制%v/双参数%v", proto, family, forced, two)
					t.Run(name, func(t *testing.T) {
						s := newReleaseServer(t, proto+family, func(int) (bool, []byte) { return true, nil })
						args := []string{"--json", "--timeout", "700ms"}
						if proto == "udp" {
							args = append(args, "--udp")
						}
						if forced {
							args = append(args, "--ipv"+family)
						}
						if two {
							h, p, _ := net.SplitHostPort(s.address)
							args = append(args, h, p)
						} else {
							args = append(args, s.address)
						}
						out, errb := releaseRun(t, bin, args, nil, 0)
						e := releaseEnvelope(t, out)
						wantStatus := "open"
						if proto == "udp" {
							wantStatus = "reply"
						}
						if !e.OK || e.Result == nil || e.Result.Status != wantStatus || !e.Result.Reachable || e.Error != nil || e.Result.Target != s.address || !strings.Contains(out, "\n  ") || errb != "" {
							t.Fatalf("envelope=%+v stderr=%q", e, errb)
						}
						s.expect(t, 1)
					})
				}
			}
		}
	}
	// 非空应答同样成功；空载荷恰好一次，未偷偷重试。
	t.Run("UDP非空应答", func(t *testing.T) {
		s := newReleaseServer(t, "udp4", func(int) (bool, []byte) { return true, []byte("答复") })
		releaseRun(t, bin, []string{"--udp", "-q", s.address}, nil, 0)
		s.expect(t, 1)
	})
}

func TestReleaseHelpExamples(t *testing.T) {
	bin := buildPortcheck(t)
	out, _ := releaseRun(t, bin, []string{"--version"}, nil, 0)
	if out != "portcheck 0.5.0\n" {
		t.Fatal(out)
	}
	out, _ = releaseRun(t, bin, []string{"--help"}, nil, 0)
	if !strings.Contains(out, "示例") || !strings.Contains(out, "| portcheck -q -") {
		t.Fatal(out)
	}
	for i, args := range [][]string{{"127.0.0.1:1"}, {"127.0.0.1", "1"}, {"--json", "127.0.0.1:1"}, {"--timeout", "500ms", "127.0.0.1:1"}, {"--ipv4", "127.0.0.1:1"}, {"--ipv6", "[::1]:1"}, {"--udp", "127.0.0.1:1"}, {"-q", "-"}} {
		t.Run(fmt.Sprint(i+1), func(t *testing.T) {
			var input []byte
			if i == 7 {
				input = []byte("127.0.0.1:1\n[::1]:1\n")
			}
			out, _ := releaseRun(t, bin, args, input, 1)
			if i == 7 && out != "refused\nrefused\n" {
				t.Fatal(out)
			}
			if i == 2 {
				e := releaseEnvelope(t, out)
				if e.OK || e.Result == nil || e.Error == nil {
					t.Fatal(out)
				}
			}
		})
	}
}

func TestReleasePreflight(t *testing.T) {
	bin := buildPortcheck(t)
	bad := []string{"bad", "127.0.0.1 80", "127.0.0.1:80 #尾注", "*:80", "web?:80", "127.0.0.0/24:80", "127.0.0.1:80-90", "::1:80", "-", "\xff:80", "127.0.0.1:80\x00", "\uFEFF127.0.0.1:80", "127.0.0.1:0"}
	for i, line := range bad {
		t.Run(fmt.Sprint(i), func(t *testing.T) {
			s := newReleaseServer(t, "tcp4", nil)
			out, _ := releaseRun(t, bin, []string{"--json", "-"}, []byte(s.address+"\n\n"+line+"\n"), 3)
			e := releaseEnvelope(t, out)
			if e.Result != nil || e.Error == nil || e.Error.Code != "invalid_input" || !strings.Contains(e.Error.Message, "第 3 行") {
				t.Fatal(out)
			}
			s.expect(t, 0)
		})
	}
	for i, input := range []string{"", "\n \t\r\n", "\uFEFF"} {
		t.Run(fmt.Sprintf("全空%d", i), func(t *testing.T) {
			out, _ := releaseRun(t, bin, []string{"--json", "-"}, []byte(input), 3)
			e := releaseEnvelope(t, out)
			if e.Result != nil || e.Error == nil || e.Error.Code != "invalid_input" {
				t.Fatal(out)
			}
		})
	}
	t.Run("坏行后超长优先读取错误", func(t *testing.T) {
		s := newReleaseServer(t, "tcp4", nil)
		input := s.address + "\nbad\n" + strings.Repeat(" ", 1024*1024+1)
		out, _ := releaseRun(t, bin, []string{"--json", "-"}, []byte(input), 1)
		e := releaseEnvelope(t, out)
		if e.Result != nil || e.Error == nil || e.Error.Code != "io_error" {
			t.Fatal(out)
		}
		s.expect(t, 0)
	})
	for i, ending := range []string{"", "\n", "\r\n"} {
		for _, bom := range []string{"", "\uFEFF"} {
			t.Run(fmt.Sprintf("1MiB%d_BOM%v", i, bom != ""), func(t *testing.T) {
				s := newReleaseServer(t, "tcp4", nil)
				exact := strings.Repeat(" ", 1024*1024-len(s.address)) + s.address
				releaseRun(t, bin, []string{"-q", "-"}, []byte(bom+exact+ending), 0)
				s.expect(t, 1)
				out, _ := releaseRun(t, bin, []string{"--json", "-"}, []byte(bom+" "+exact+ending), 1)
				e := releaseEnvelope(t, out)
				if e.Error == nil || e.Error.Code != "io_error" || e.Result != nil {
					t.Fatal(out)
				}
				s.expect(t, 1)
			})
		}
	}
}

func TestReleaseBatchAndStreams(t *testing.T) {
	bin := buildPortcheck(t)
	for i, args := range [][]string{{"--no-color", "-"}, {"-q", "-vv", "-"}, {"--json", "-q", "-vv", "-"}, {"-vv", "--no-color", "-"}} {
		t.Run(fmt.Sprint(i), func(t *testing.T) {
			s := newReleaseServer(t, "tcp4", nil)
			s6 := newReleaseServer(t, "tcp6", nil)
			input := "\uFEFF \t" + s.address + " \r\n\r\n" + s6.address + "\n" + s.address
			out, errb := releaseRun(t, bin, args, []byte(input), 0)
			lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
			if len(lines) != 3 {
				t.Fatal(out)
			}
			if i == 1 {
				if out != "open\nopen\nopen\n" || errb != "" {
					t.Fatal(out, errb)
				}
			} else if i == 2 {
				for j, line := range lines {
					e := releaseEnvelope(t, line)
					want := []string{s.address, s6.address, s.address}[j]
					if !e.OK || e.Result == nil || e.Result.Target != want {
						t.Fatal(line)
					}
				}
				if errb != "" {
					t.Fatal(errb)
				}
			} else {
				if !strings.HasPrefix(lines[0], s.address) || !strings.HasPrefix(lines[1], s6.address) || !strings.HasPrefix(lines[2], s.address) {
					t.Fatal(out)
				}
			}
			if i == 3 && (strings.Count(errb, "portcheck: dial") != 3 || strings.Count(errb, "elapsed_ms=") != 3) {
				t.Fatal(errb)
			}
			if strings.Contains(out+errb, "\x1b[") {
				t.Fatal("非TTY/显式禁色不得ANSI")
			}
			s.expect(t, 2)
			s6.expect(t, 1)
		})
	}
	// 同一静默桩前两次不答、第三次空应答：验证串行、独立预算、超时后继续及聚合1。
	t.Run("UDP串行独立预算", func(t *testing.T) {
		s := newReleaseServer(t, "udp4", func(n int) (bool, []byte) { return n == 3, nil })
		out, errb := releaseRun(t, bin, []string{"--json", "--udp", "--timeout", "180ms", "-"}, []byte(strings.Repeat(s.address+"\n", 3)), 1)
		lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
		if len(lines) != 3 || errb != "" {
			t.Fatal(out, errb)
		}
		for i, line := range lines {
			e := releaseEnvelope(t, line)
			if e.Result == nil || e.Result.TimeoutMs != 180 || e.OK != (i == 2) {
				t.Fatal(line)
			}
			if i < 2 && (e.Result.Status != "no_reply" || e.Result.LastMessage != "timeout" || e.Result.ElapsedMs < 130) {
				t.Fatal(line)
			}
		}
		s.expect(t, 3)
		ev := s.snapshot()
		for i := 1; i < 3; i++ {
			if ev[i].At.Sub(ev[i-1].At) < 130*time.Millisecond {
				t.Fatal("存在并发或未按独立预算等待", ev)
			}
		}
	})
	for _, args := range [][]string{{"--ipv4", "[::1]:1"}, {"--ipv6", "127.0.0.1:1"}, {"--udp", "--ipv4", "[::1]:1"}, {"--udp", "--ipv6", "127.0.0.1:1"}} {
		releaseRun(t, bin, args, nil, 1)
	}
}

// 让stdin管道保持打开且无数据，证明前置校验及非批处理不等待EOF；注入计数测试另行证明Read次数为0。
func TestReleaseDoesNotWaitForStdin(t *testing.T) {
	bin := buildPortcheck(t)
	for i, c := range []struct {
		args []string
		exit int
	}{{[]string{"--json", "--unknown", "-"}, 2}, {[]string{"--json", "--ipv4", "--ipv6", "--timeout", "bad", "-"}, 2}, {[]string{"--json", "-", "80"}, 2}, {[]string{"--json", "--timeout", "0s", "-"}, 2}, {[]string{"--json", "--timeout", "bad", "-"}, 3}, {[]string{"--help", "-"}, 0}, {[]string{"-V", "-"}, 0}, {[]string{"-q", "127.0.0.1:1"}, 1}} {
		t.Run(fmt.Sprint(i), func(t *testing.T) {
			r, w, err := os.Pipe()
			if err != nil {
				t.Fatal(err)
			}
			defer r.Close()
			defer w.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, c.args...)
			cmd.Stdin = r
			var out, errb bytes.Buffer
			cmd.Stdout = &out
			cmd.Stderr = &errb
			start := time.Now()
			err = cmd.Run()
			exit := 0
			if err != nil {
				if e, ok := err.(*exec.ExitError); ok {
					exit = e.ExitCode()
				} else {
					t.Fatal(err)
				}
			}
			elapsed := time.Since(start)
			defer releaseEvidence(t, c.args, nil, out.Bytes(), errb.Bytes(), exit, elapsed)
			if ctx.Err() != nil || exit != c.exit {
				t.Fatalf("exit=%d timeout=%v", exit, ctx.Err())
			}
		})
	}
}

// 实际OS管道在第一行后断开；第二目标由应答闸门固定时序，第三目标必须零探测。
func TestReleaseBrokenPipe(t *testing.T) {
	bin := buildPortcheck(t)
	for _, mode := range [][]string{{"-q"}, {"--json"}, {}} {
		t.Run(fmt.Sprint(mode), func(t *testing.T) {
			first := newReleaseServer(t, "udp4", func(int) (bool, []byte) { return true, nil })
			ready, gate := make(chan struct{}), make(chan struct{})
			var once sync.Once
			unblock := func() { once.Do(func() { close(gate) }) }
			defer unblock()
			second := newReleaseServer(t, "udp4", func(int) (bool, []byte) { close(ready); <-gate; return true, nil })
			next := newReleaseServer(t, "udp4", nil)
			r, w, err := os.Pipe()
			if err != nil {
				t.Fatal(err)
			}
			defer r.Close()
			defer w.Close()
			args := append(append([]string{}, mode...), "--udp", "--timeout", "5s", "-")
			input := []byte(first.address + "\n" + second.address + "\n" + next.address + "\n")
			ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, args...)
			cmd.Stdin = bytes.NewReader(input)
			cmd.Stdout = w
			var errb bytes.Buffer
			cmd.Stderr = &errb
			start := time.Now()
			if err := cmd.Start(); err != nil {
				t.Fatal(err)
			}
			defer func() {
				if cmd.ProcessState == nil {
					_ = cmd.Process.Kill()
					_ = cmd.Wait()
				}
			}()
			// Windows匿名管道不支持SetReadDeadline；进程期限到达时关闭父进程双端，
			// 配合CommandContext终止子进程，使读端有界退出，保留同样的真实断管断言。
			stopRead := context.AfterFunc(ctx, func() { _ = w.Close(); _ = r.Close() })
			defer stopRead()
			// 按字节读到完整首行，避免缓冲预读吞掉用于验证的字节。
			var saved []byte
			one := make([]byte, 1)
			for {
				if _, err := r.Read(one); err != nil {
					t.Fatal(err)
				}
				saved = append(saved, one[0])
				if one[0] == '\n' {
					break
				}
			}
			select {
			case <-ready:
			case <-ctx.Done():
				t.Fatal("第二个目标未到达闸门")
			}
			_ = r.Close()
			unblock()
			err = cmd.Wait()
			exit := 0
			if ee, ok := err.(*exec.ExitError); ok {
				exit = ee.ExitCode()
			} else if err != nil {
				t.Fatal(err)
			}
			elapsed := time.Since(start)
			defer releaseEvidence(t, args, input, saved, errb.Bytes(), exit, elapsed)
			if exit != 1 || ctx.Err() != nil || !strings.Contains(errb.String(), "输出错误（io_error）") {
				t.Fatalf("exit=%d err=%q", exit, errb.String())
			}
			if len(saved) == 0 || bytes.Count(saved, []byte("\n")) != 1 {
				t.Fatal("首行未保留")
			}
			first.expect(t, 1)
			second.expect(t, 1)
			next.expect(t, 0)
		})
	}
	for i, c := range []struct {
		args  []string
		input string
		exit  int
	}{{[]string{"--json", "-"}, "bad\n", 1}, {[]string{"-"}, "bad\n", 3}, {[]string{"--json", "--ipv4", "--ipv6", "-"}, "", 1}, {[]string{"--json", "--timeout", "bad", "-"}, "", 1}, {[]string{"--json", "--unknown", "-"}, "", 1}, {[]string{"--json", "-", "80"}, "", 1}, {[]string{"--json", "-"}, strings.Repeat(" ", 1024*1024+1), 1}} {
		t.Run(fmt.Sprintf("预检%d", i), func(t *testing.T) {
			r, w, err := os.Pipe()
			if err != nil {
				t.Fatal(err)
			}
			_ = r.Close()
			defer w.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, c.args...)
			cmd.Stdin = strings.NewReader(c.input)
			cmd.Stdout = w
			var errb bytes.Buffer
			cmd.Stderr = &errb
			start := time.Now()
			err = cmd.Run()
			exit := 0
			if ee, ok := err.(*exec.ExitError); ok {
				exit = ee.ExitCode()
			} else if err != nil {
				t.Fatal(err)
			}
			elapsed := time.Since(start)
			defer releaseEvidence(t, c.args, []byte(c.input), nil, errb.Bytes(), exit, elapsed)
			if ctx.Err() != nil || exit != c.exit {
				t.Fatalf("exit=%d want=%d", exit, c.exit)
			}
			if c.exit == 1 && !strings.Contains(errb.String(), "io_error") {
				t.Fatal(errb.String())
			}
		})
	}
}

func releaseSignalScenario(t *testing.T, bin string, want int, send func(int) error) {
	t.Helper()
	first := newReleaseServer(t, "udp4", func(int) (bool, []byte) { return true, nil })
	current := newReleaseServer(t, "udp4", nil)
	next := newReleaseServer(t, "udp4", nil)
	args := []string{"--udp", "--timeout", "30s", "--no-color", "-"}
	input := []byte(first.address + "\n" + current.address + "\n" + next.address + "\n")
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, bin, args...)
	cmd.Stdin = bytes.NewReader(input)
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	start := time.Now()
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	deadline := time.Now().Add(4 * time.Second)
	for len(current.snapshot()) == 0 && time.Now().Before(deadline) {
		time.Sleep(5 * time.Millisecond)
	}
	if len(current.snapshot()) != 1 {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		t.Fatal("当前目标未收到空探测包")
	}
	sent := time.Now()
	if err := send(cmd.Process.Pid); err != nil {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		t.Fatal(err)
	}
	err := cmd.Wait()
	exit := 0
	if ee, ok := err.(*exec.ExitError); ok {
		exit = ee.ExitCode()
	} else if err != nil {
		t.Fatal(err)
	}
	elapsed := time.Since(start)
	defer releaseEvidence(t, args, input, out.Bytes(), errb.Bytes(), exit, elapsed)
	if ctx.Err() != nil || exit != want || time.Since(sent) > 3*time.Second {
		t.Fatalf("信号退出=%d want=%d timeout=%v", exit, want, ctx.Err())
	}
	if strings.Count(out.String(), "\n") != 1 || !strings.HasPrefix(out.String(), first.address) || strings.Contains(out.String(), current.address) || !strings.Contains(errb.String(), "interrupted") {
		t.Fatalf("stdout=%q stderr=%q", out.String(), errb.String())
	}
	first.expect(t, 1)
	current.expect(t, 1)
	next.expect(t, 0)
}

func TestReleaseColorAndSingleStreams(t *testing.T) {
	bin := buildPortcheck(t)
	for i, c := range []struct {
		args     []string
		noColor  string
		progress bool
	}{{[]string{"-vv"}, "", true}, {[]string{"-vv", "--no-color"}, "", true}, {[]string{"-vv"}, "1", true}, {[]string{"-q", "-vv"}, "", false}, {[]string{"--json", "-vv"}, "", false}} {
		t.Run(fmt.Sprint(i), func(t *testing.T) {
			t.Setenv("NO_COLOR", c.noColor)
			s := newReleaseServer(t, "tcp4", nil)
			out, errb := releaseRun(t, bin, append(c.args, s.address), nil, 0)
			if strings.Contains(out+errb, "\x1b[") {
				t.Fatal("重定向/NO_COLOR/--no-color均不得出现ANSI")
			}
			if strings.Contains(errb, "dial tcp") != c.progress {
				t.Fatal(errb)
			}
			s.expect(t, 1)
		})
	}
	// 颜色的TTY判定注入；实际产品路径上面的重定向测试与该证据分开。
	for _, c := range []struct {
		tty, flag bool
		env       string
		want      bool
	}{{true, false, "", true}, {true, true, "", false}, {true, false, "1", false}, {false, false, "", false}} {
		t.Run(fmt.Sprintf("注入颜色_%v_%v_%s", c.tty, c.flag, c.env), func(t *testing.T) {
			t.Setenv("NO_COLOR", c.env)
			var out, errb bytes.Buffer
			args := []string{"-v", "127.0.0.1:80"}
			if c.flag {
				args = append(args, "--no-color")
			}
			rec := &dialRecorder{open: map[string]bool{"127.0.0.1:80": true}}
			code := run(args, &out, &errb, failReader{}, c.tty, deps{dial: rec.dial})
			if code != 0 || strings.Contains(errb.String(), "\x1b[") != c.want {
				t.Fatalf("code=%d stderr=%q", code, errb.String())
			}
			t.Logf("注入TTY=%v flag=%v NO_COLOR=%q stderr=%q", c.tty, c.flag, c.env, errb.String())
		})
	}
}

func TestBatchLateReadFailureOverridesInvalidPrefix(t *testing.T) {
	rec := &dialRecorder{}
	input := io.MultiReader(strings.NewReader("127.0.0.1:80\n\nbad\n"), failReader{})
	out, errb, code := runWith(input, deps{dial: rec.dial}, "--json", "-")
	e := releaseEnvelope(t, out)
	if code != 1 || rec.count() != 0 || e.Result != nil || e.Error == nil || e.Error.Code != "io_error" {
		t.Fatalf("code=%d dials=%d out=%s stderr=%s", code, rec.count(), out, errb)
	}
	t.Logf("注入读取错误：dials=%d stdout=%s stderr=%s", rec.count(), out, errb)
}
