package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"os"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/portcheck/core"
	"github.com/xutils/xutils-go/internal/portcheck/output"
	"github.com/xutils/xutils-go/internal/portcheck/udptest"
)

// fakeConn 是注入拨号返回的连接；TCP 探测只 Close，不读写。
type fakeConn struct{}

func (fakeConn) Read([]byte) (int, error)         { return 0, io.EOF }
func (fakeConn) Write(b []byte) (int, error)      { return len(b), nil }
func (fakeConn) Close() error                     { return nil }
func (fakeConn) LocalAddr() net.Addr              { return &net.TCPAddr{} }
func (fakeConn) RemoteAddr() net.Addr             { return &net.TCPAddr{} }
func (fakeConn) SetDeadline(time.Time) error      { return nil }
func (fakeConn) SetReadDeadline(time.Time) error  { return nil }
func (fakeConn) SetWriteDeadline(time.Time) error { return nil }

var errRefused = &net.OpError{Op: "dial", Net: "tcp", Err: syscall.ECONNREFUSED}

// dialRecorder 记录每次拨号；open 集合内的地址返回连接，其余拒绝。
type dialRecorder struct {
	mu       sync.Mutex
	open     map[string]bool
	calls    []string
	networks []string
	hook     func(ctx context.Context, n int, address string) (net.Conn, error, bool)
}

func (d *dialRecorder) dial(ctx context.Context, network, address string) (net.Conn, error) {
	d.mu.Lock()
	d.calls = append(d.calls, address)
	d.networks = append(d.networks, network)
	n := len(d.calls)
	d.mu.Unlock()
	if d.hook != nil {
		if c, err, handled := d.hook(ctx, n, address); handled {
			return c, err
		}
	}
	if d.open[address] {
		return fakeConn{}, nil
	}
	return nil, errRefused
}

func (d *dialRecorder) count() int {
	d.mu.Lock()
	defer d.mu.Unlock()
	return len(d.calls)
}

// stepClock 每次调用前进 1.2ms，使每个目标的 elapsed 恒为 1.2ms。
func stepClock() func() time.Time {
	var mu sync.Mutex
	t := time.Date(2026, 11, 8, 0, 0, 0, 0, time.UTC)
	return func() time.Time {
		mu.Lock()
		defer mu.Unlock()
		t = t.Add(1200 * time.Microsecond)
		return t
	}
}

// countingReader 记录 Read 次数，证明某些路径不读 stdin。
type countingReader struct {
	r io.Reader
	n int
}

func (c *countingReader) Read(p []byte) (int, error) {
	c.n++
	return c.r.Read(p)
}

type failReader struct{}

func (failReader) Read([]byte) (int, error) { return 0, errors.New("stdin exploded") }

func runWith(stdin io.Reader, d deps, args ...string) (string, string, int) {
	var out, errb bytes.Buffer
	exit := run(args, &out, &errb, stdin, false, d)
	return out.String(), errb.String(), exit
}

const goldenInput = "\uFEFF127.0.0.1:8080\r\n\r\n[::1]:1\r\n   \r\nlocalhost:65535\r\n127.0.0.1:8080"

func goldenDeps() (*dialRecorder, deps) {
	rec := &dialRecorder{open: map[string]bool{"127.0.0.1:8080": true}}
	return rec, deps{dial: rec.dial, now: stepClock()}
}

func TestBatchGoldenHuman(t *testing.T) {
	rec, d := goldenDeps()
	out, errb, exit := runWith(strings.NewReader(goldenInput), d, "--no-color", "-")
	want := "" +
		"127.0.0.1:8080   open            1.2ms\n" +
		"[::1]:1          refused         1.2ms  connection refused\n" +
		"localhost:65535  refused         1.2ms  connection refused\n" +
		"127.0.0.1:8080   open            1.2ms\n"
	if out != want {
		t.Fatalf("人类轨字节不符：\n得到 %q\n期望 %q", out, want)
	}
	if exit != core.ExitUnreachable || errb != "" {
		t.Fatalf("exit=%d stderr=%q", exit, errb)
	}
	if strings.Join(rec.calls, ",") != "127.0.0.1:8080,[::1]:1,localhost:65535,127.0.0.1:8080" {
		t.Fatalf("探测顺序/重复：%v", rec.calls)
	}
}

func TestBatchGoldenQuiet(t *testing.T) {
	_, d := goldenDeps()
	out, errb, exit := runWith(strings.NewReader(goldenInput), d, "-q", "-")
	if out != "open\nrefused\nrefused\nopen\n" || errb != "" || exit != core.ExitUnreachable {
		t.Fatalf("out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestBatchGoldenJSONL(t *testing.T) {
	_, d := goldenDeps()
	out, errb, exit := runWith(strings.NewReader(goldenInput), d, "--json", "-q", "-")
	open := `{"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":true,"result":{"host":"127.0.0.1","port":8080,"target":"127.0.0.1:8080","reachable":true,"status":"open","elapsed_ms":1.2,"timeout_ms":3000,"last_message":"connected"},"error":null}` + "\n"
	want := open +
		`{"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":false,"result":{"host":"::1","port":1,"target":"[::1]:1","reachable":false,"status":"refused","elapsed_ms":1.2,"timeout_ms":3000,"last_message":"connection refused"},"error":{"code":"unreachable","message":"[::1]:1 refused (connection refused)"}}` + "\n" +
		`{"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":false,"result":{"host":"localhost","port":65535,"target":"localhost:65535","reachable":false,"status":"refused","elapsed_ms":1.2,"timeout_ms":3000,"last_message":"connection refused"},"error":{"code":"unreachable","message":"localhost:65535 refused (connection refused)"}}` + "\n" +
		open
	if out != want {
		t.Fatalf("JSONL 字节不符：\n得到 %s\n期望 %s", out, want)
	}
	if errb != "" || exit != core.ExitUnreachable {
		t.Fatalf("err=%q exit=%d", errb, exit)
	}
}

func TestBatchAllOpenIsZero(t *testing.T) {
	rec := &dialRecorder{open: map[string]bool{"a.test:1": true, "b.test:2": true}}
	out, _, exit := runWith(strings.NewReader("a.test:1\nb.test:2\n"), deps{dial: rec.dial}, "-q", "-")
	if exit != core.ExitOK || out != "open\nopen\n" {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
}

func TestBatchBadLinesProbeNothing(t *testing.T) {
	cases := []struct {
		name string
		in   string
		code string
		exit int
		msg  string
	}{
		{"bad line after good", "127.0.0.1:8080\n\nbad line\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 3 行"},
		{"empty", "", core.CodeInvalidInput, core.ExitInvalidInput, "没有有效目标"},
		{"blank only", "\r\n  \n", core.CodeInvalidInput, core.ExitInvalidInput, "没有有效目标"},
		{"range", "127.0.0.1:8080\n127.0.0.1:80-90\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
		{"invalid UTF-8", "127.0.0.1:8080\n\xff:80\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
		{"NUL", "127.0.0.1:8080\nlocal\x00host:80\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
		{"comment", "127.0.0.1:8080\n#web:80\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
		{"wildcard", "127.0.0.1:8080\n*:80\n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
		{"dash line", "127.0.0.1:8080\n - \n", core.CodeInvalidInput, core.ExitInvalidInput, "stdin 第 2 行"},
	}
	for _, c := range cases {
		t.Run(c.name+"/json", func(t *testing.T) {
			rec := &dialRecorder{open: map[string]bool{"127.0.0.1:8080": true}}
			out, _, exit := runWith(strings.NewReader(c.in), deps{dial: rec.dial}, "--json", "-")
			if exit != c.exit || rec.count() != 0 {
				t.Fatalf("exit=%d 探测次数=%d，期望 %d / 0", exit, rec.count(), c.exit)
			}
			if !strings.HasPrefix(out, "{\n  \"tool\"") || strings.Count(out, "\"tool\"") != 1 {
				t.Fatalf("应只输出一个缩进 envelope：%q", out)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatal(err)
			}
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.code || !strings.Contains(env.Error.Message, c.msg) {
				t.Fatalf("envelope=%+v err=%+v", env, env.Error)
			}
		})
		t.Run(c.name+"/human", func(t *testing.T) {
			rec := &dialRecorder{}
			out, errb, exit := runWith(strings.NewReader(c.in), deps{dial: rec.dial}, "-")
			if exit != c.exit || rec.count() != 0 || out != "" || !strings.Contains(errb, c.msg) {
				t.Fatalf("exit=%d dials=%d out=%q err=%q", exit, rec.count(), out, errb)
			}
		})
	}
}

func TestBatchReadErrorIsIOError(t *testing.T) {
	rec := &dialRecorder{}
	out, errb, exit := runWith(failReader{}, deps{dial: rec.dial}, "--json", "-")
	if exit != core.ExitUnreachable || rec.count() != 0 {
		t.Fatalf("exit=%d dials=%d", exit, rec.count())
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result != nil || env.Error == nil || env.Error.Code != core.CodeIOError || !strings.Contains(env.Error.Message, "读取 stdin 失败") {
		t.Fatalf("envelope=%+v", env.Error)
	}
	if !strings.Contains(errb, "读取 stdin 失败") {
		t.Fatalf("stderr=%q", errb)
	}

	long := "127.0.0.1:8080\n" + strings.Repeat("a", 1024*1024+1) + ":1\n"
	_, _, exit = runWith(strings.NewReader(long), deps{dial: rec.dial}, "-q", "-")
	if exit != core.ExitUnreachable || rec.count() != 0 {
		t.Fatalf("超长行：exit=%d dials=%d", exit, rec.count())
	}
}

func TestBatchPrechecksDoNotReadStdin(t *testing.T) {
	cases := []struct {
		name string
		args []string
		exit int
	}{
		{"dash plus port", []string{"-", "80"}, core.ExitUsage},
		{"host plus dash", []string{"127.0.0.1", "-"}, core.ExitUsage},
		{"dash dash", []string{"-", "-"}, core.ExitUsage},
		{"zero timeout", []string{"--timeout", "0s", "-"}, core.ExitUsage},
		{"bad timeout", []string{"--timeout", "soon", "-"}, core.ExitInvalidInput},
		{"family conflict", []string{"--ipv4", "--ipv6", "-"}, core.ExitUsage},
		{"help wins", []string{"--help", "-"}, core.ExitOK},
		{"version wins", []string{"-V", "-"}, core.ExitOK},
		{"single target", []string{"127.0.0.1:8080"}, core.ExitOK},
		{"spaced dash is not batch", []string{" - "}, core.ExitInvalidInput},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			cr := &countingReader{r: strings.NewReader("127.0.0.1:8080\n")}
			rec := &dialRecorder{open: map[string]bool{"127.0.0.1:8080": true}}
			out, _, exit := runWith(cr, deps{dial: rec.dial}, append([]string{"--json"}, c.args...)...)
			if exit != c.exit {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.exit, out)
			}
			if cr.n != 0 {
				t.Fatalf("不得读取 stdin，读了 %d 次", cr.n)
			}
		})
	}
	_, errb, _ := runWith(strings.NewReader(""), deps{}, "-", "80")
	if !strings.Contains(errb, "- 只能作为唯一位置参数") {
		t.Fatalf("stderr=%q", errb)
	}
}

func TestBatchOptionsApplyToEveryTarget(t *testing.T) {
	cases := []struct {
		args []string
		want string
	}{
		{[]string{"--udp", "--ipv4"}, "udp4"},
		{[]string{"--ipv6"}, "tcp6"},
		{[]string{"--udp"}, "udp"},
		{nil, "tcp"},
	}
	for _, c := range cases {
		rec := &dialRecorder{}
		args := append(append([]string{"-q"}, c.args...), "-")
		_, _, _ = runWith(strings.NewReader("a.test:1\nb.test:2\nc.test:3\n"), deps{dial: rec.dial}, args...)
		if len(rec.networks) != 3 {
			t.Fatalf("%v：拨号 %d 次", c.args, len(rec.networks))
		}
		for _, n := range rec.networks {
			if n != c.want {
				t.Fatalf("%v：network=%v，期望每个都是 %s", c.args, rec.networks, c.want)
			}
		}
	}
}

func TestBatchTimeoutPerTarget(t *testing.T) {
	const timeout = 300 * time.Millisecond
	var remaining []time.Duration
	rec := &dialRecorder{}
	rec.hook = func(ctx context.Context, n int, _ string) (net.Conn, error, bool) {
		dl, _ := ctx.Deadline()
		remaining = append(remaining, time.Until(dl))
		if n == 1 {
			<-ctx.Done()
			return nil, ctx.Err(), true
		}
		return fakeConn{}, nil, true
	}
	out, _, exit := runWith(strings.NewReader("slow.test:1\nfast.test:2\n"), deps{dial: rec.dial}, "--timeout", "300ms", "-q", "-")
	if exit != core.ExitUnreachable || out != "timeout\nopen\n" {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if len(remaining) != 2 || remaining[1] < timeout/2 {
		t.Fatalf("第二个目标应有独立的 %v 预算，剩余=%v", timeout, remaining)
	}
}

func TestSingleTargetCancelRefusalKeepsStderrOrder(t *testing.T) {
	signals := make(chan os.Signal, 1)
	rec := &dialRecorder{}
	rec.hook = func(ctx context.Context, _ int, _ string) (net.Conn, error, bool) {
		signals <- os.Interrupt
		<-ctx.Done()
		return nil, errRefused, true
	}
	out, stderr, exit := runWith(nil, deps{dial: rec.dial, now: stepClock(), signals: signals}, "--udp", "-vv", "--no-color", "a.test:1")
	if exit != core.ExitUnreachable || out != "a.test:1  refused  1.2ms  connection refused\n" {
		t.Fatalf("exit=%d stdout=%q", exit, out)
	}
	want := "portcheck: dial udp a.test:1\nportcheck: interrupted\nportcheck: connection refused elapsed_ms=1.200\n"
	if stderr != want {
		t.Fatalf("stderr=%q want=%q", stderr, want)
	}
}

func TestBatchCancelStopsRemaining(t *testing.T) {
	assertBatchCancel(t, os.Interrupt, core.ExitInterrupted, false)
	assertBatchCancel(t, os.Interrupt, core.ExitInterrupted, true)
}

// assertBatchCancel：第 2 个目标探测中途收到信号。succeed=true 时拨号在取消后仍返回成功，
// 证明「探测返回时已取消」同样不写结果。第 3 个目标不得被探测。
func assertBatchCancel(t *testing.T, sig os.Signal, want int, succeed bool) {
	t.Helper()
	sigCh := make(chan os.Signal, 1)
	rec := &dialRecorder{open: map[string]bool{"a.test:1": true, "c.test:3": true}}
	rec.hook = func(ctx context.Context, n int, _ string) (net.Conn, error, bool) {
		if n != 2 {
			return nil, nil, false
		}
		sigCh <- sig
		<-ctx.Done()
		if succeed {
			return fakeConn{}, nil, true
		}
		return nil, ctx.Err(), true
	}
	var out, errb bytes.Buffer
	exit := run([]string{"--no-color", "-"}, &out, &errb, strings.NewReader("a.test:1\nb.test:2\nc.test:3\n"), false, deps{dial: rec.dial, now: stepClock(), signals: sigCh})
	if exit != want {
		t.Fatalf("exit=%d 期望 %d", exit, want)
	}
	if rec.count() != 2 {
		t.Fatalf("取消后不得再探测，拨号 %d 次：%v", rec.count(), rec.calls)
	}
	if out.String() != "a.test:1  open            1.2ms\n" {
		t.Fatalf("已写出的行应保留且只有第一行：%q", out.String())
	}
	if errb.String() != "portcheck: interrupted\n" {
		t.Fatalf("stderr=%q", errb.String())
	}
}

// failAfterWriter 前 n 次写成功，之后返回写错误（模拟 stdout 断管）。
type failAfterWriter struct {
	n   int
	buf bytes.Buffer
}

func (w *failAfterWriter) Write(p []byte) (int, error) {
	if w.n <= 0 {
		return 0, errors.New("write |1: broken pipe")
	}
	w.n--
	return w.buf.Write(p)
}

func TestBatchStdoutWriteFailure(t *testing.T) {
	for _, mode := range [][]string{{"-q"}, {"--json"}, {}} {
		rec := &dialRecorder{open: map[string]bool{"a.test:1": true, "b.test:2": true, "c.test:3": true}}
		w := &failAfterWriter{n: 1}
		var errb bytes.Buffer
		args := append(append([]string{}, mode...), "-")
		exit := run(args, w, &errb, strings.NewReader("a.test:1\nb.test:2\nc.test:3\n"), false, deps{dial: rec.dial})
		if exit != core.ExitUnreachable {
			t.Fatalf("%v：exit=%d", mode, exit)
		}
		if rec.count() != 2 {
			t.Fatalf("%v：写失败后不得再探测，拨号 %d 次", mode, rec.count())
		}
		if strings.Count(w.buf.String(), "\n") != 1 {
			t.Fatalf("%v：已写出的第一行应保留：%q", mode, w.buf.String())
		}
		if !strings.Contains(errb.String(), "portcheck: 输出错误（io_error）") {
			t.Fatalf("%v：stderr=%q", mode, errb.String())
		}
	}

	// 前置错误要写入已断开的 stdout（--json）：io_error / 1；人类轨只写 stderr，仍为 3。
	var errb bytes.Buffer
	exit := run([]string{"--json", "-"}, &failAfterWriter{}, &errb, strings.NewReader("bad\n"), false, deps{})
	if exit != core.ExitUnreachable || !strings.Contains(errb.String(), "io_error") {
		t.Fatalf("json 坏行 + 断管：exit=%d err=%q", exit, errb.String())
	}
	errb.Reset()
	exit = run([]string{"-"}, &failAfterWriter{}, &errb, strings.NewReader("bad\n"), false, deps{})
	if exit != core.ExitInvalidInput {
		t.Fatalf("人类轨坏行 + 断管：exit=%d", exit)
	}
}

func TestBatchFatalBrokenPipe(t *testing.T) {
	for _, args := range [][]string{
		{"--json", "--unknown", "-"},
		{"--json", "--timeout", "-"},
		{"--json", "--ipv4", "--ipv6", "-"},
		{"--json", "-", "80"},
		{"--json", "--timeout", "0s", "-"},
		{"--json", "--timeout", "soon", "-"},
		{"--json", "-"},
	} {
		var stderr bytes.Buffer
		rec := &dialRecorder{}
		exit := run(args, &failAfterWriter{}, &stderr, strings.NewReader("bad\n"), false, deps{dial: rec.dial})
		if exit != core.ExitUnreachable || rec.count() != 0 || !strings.Contains(stderr.String(), "io_error") {
			t.Fatalf("%v: exit=%d dials=%d stderr=%q", args, exit, rec.count(), stderr.String())
		}
	}
	var stderr bytes.Buffer
	if exit := run([]string{"--json", "-"}, &failAfterWriter{}, &stderr, failReader{}, false, deps{}); exit != core.ExitUnreachable || !strings.Contains(stderr.String(), "输出错误（io_error）") {
		t.Fatalf("读取失败+断管: exit=%d stderr=%q", exit, stderr.String())
	}
}

type blockedWriter struct {
	entered chan struct{}
	release chan struct{}
}

func (w blockedWriter) Write(p []byte) (int, error) {
	close(w.entered)
	<-w.release
	return len(p), nil
}

func TestBatchCancellationPrecedesBlockedStderr(t *testing.T) {
	signals := make(chan os.Signal, 1)
	cancelled := make(chan struct{})
	rec := &dialRecorder{}
	rec.hook = func(ctx context.Context, _ int, _ string) (net.Conn, error, bool) {
		signals <- os.Interrupt
		<-ctx.Done()
		close(cancelled)
		return nil, ctx.Err(), true
	}
	w := blockedWriter{entered: make(chan struct{}), release: make(chan struct{})}
	defer close(w.release)
	done := make(chan int, 1)
	go func() {
		done <- run([]string{"-"}, io.Discard, w, strings.NewReader("a.test:1\nb.test:2\n"), false, deps{dial: rec.dial, signals: signals})
	}()
	select {
	case <-cancelled:
	case <-time.After(2 * time.Second):
		t.Fatal("stderr 不得阻塞当前探测的取消")
	}
	select {
	case <-w.entered:
	case <-time.After(2 * time.Second):
		t.Fatal("未输出中断诊断")
	}
	if rec.count() != 1 {
		t.Fatalf("取消后仍探测后项: %d", rec.count())
	}
	w.release <- struct{}{}
	select {
	case exit := <-done:
		if exit != core.ExitInterrupted {
			t.Fatalf("exit=%d", exit)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("释放 stderr 后未退出")
	}
}

func TestBatchVerbosePerTarget(t *testing.T) {
	rec := &dialRecorder{open: map[string]bool{"a.test:1": true}}
	_, errb, _ := runWith(strings.NewReader("a.test:1\nb.test:2\n"), deps{dial: rec.dial, now: stepClock()}, "-vv", "--no-color", "--ipv4", "-")
	want := "portcheck: dial tcp4 a.test:1\nportcheck: connected elapsed_ms=1.200\n" +
		"portcheck: dial tcp4 b.test:2\nportcheck: connection refused elapsed_ms=1.200\n"
	if errb != want {
		t.Fatalf("stderr=%q", errb)
	}
}

// listenThenClose 返回一个刚刚关闭的本机端口，用作「不通」夹具。
func listenThenClose(t *testing.T, network, addr string) string {
	t.Helper()
	ln, err := net.Listen(network, addr)
	if err != nil {
		t.Skipf("本机无法监听 %s %s：%v", network, addr, err)
	}
	a := ln.Addr().String()
	_ = ln.Close()
	return a
}

func TestBatchLocalListenerMixed(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	open := ln.Addr().String()
	closed := listenThenClose(t, "tcp4", "127.0.0.1:0")

	out, errb, exit := runCLIStdin(open+"\n"+closed+"\n"+open+"\n", "--no-color", "--timeout", "5s", "-")
	if exit != core.ExitUnreachable {
		t.Fatalf("混合应 1：exit=%d out=%q err=%q", exit, out, errb)
	}
	lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
	if len(lines) != 3 {
		t.Fatalf("应三行：%q", out)
	}
	width := len(open)
	if len(closed) > width {
		width = len(closed)
	}
	for i, wantState := range []string{"open", "refused", "open"} {
		target := []string{open, closed, open}[i]
		prefix := target + strings.Repeat(" ", width-len(target)) + "  " + wantState
		if !strings.HasPrefix(lines[i], prefix) {
			t.Fatalf("第 %d 行=%q，期望前缀 %q", i+1, lines[i], prefix)
		}
	}

	out, _, exit = runCLIStdin(open+"\n"+open+"\n", "-q", "-")
	if exit != core.ExitOK || out != "open\nopen\n" {
		t.Fatalf("全通应 0：exit=%d out=%q", exit, out)
	}
}

func TestBatchIPv6Brackets(t *testing.T) {
	ln, err := net.Listen("tcp6", "[::1]:0")
	if err != nil {
		t.Skipf("本机无法监听 ::1：%v", err)
	}
	defer ln.Close()
	out, _, exit := runCLIStdin(ln.Addr().String()+"\n", "--json", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.Host != "::1" || !strings.HasPrefix(env.Result.Target, "[::1]:") {
		t.Fatalf("result=%+v", env.Result)
	}
}

func TestBatchUDPStub(t *testing.T) {
	addr := udptest.Start(t)
	out, _, exit := runCLIStdin(addr+"\n"+addr+"\n", "--udp", "-q", "-")
	if exit != core.ExitOK || out != "reply\nreply\n" {
		t.Fatalf("UDP 桩应全通：exit=%d out=%q", exit, out)
	}

	silent, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer silent.Close()
	out, _, exit = runCLIStdin(addr+"\n"+silent.LocalAddr().String()+"\n", "--udp", "--timeout", "300ms", "--json", "-")
	if exit != core.ExitUnreachable {
		t.Fatalf("桩 + 静默端口应 1：exit=%d out=%s", exit, out)
	}
	lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
	if len(lines) != 2 {
		t.Fatalf("JSONL 应两行：%q", out)
	}
	var first, second output.Envelope
	if json.Unmarshal([]byte(lines[0]), &first) != nil || json.Unmarshal([]byte(lines[1]), &second) != nil {
		t.Fatalf("JSONL 解析失败：%q", out)
	}
	if !first.OK || first.Result.Status != "reply" || first.Result.LastMessage != "replied" || second.OK || second.Result.Status != "no_reply" || second.Result.LastMessage != "timeout" {
		t.Fatalf("first=%+v second=%+v", first.Result, second.Result)
	}
}

func runCLIStdin(stdin string, args ...string) (string, string, int) {
	return runWith(strings.NewReader(stdin), deps{}, args...)
}

func TestMalformedTargetsNeverDial(t *testing.T) {
	rec := &dialRecorder{}
	check := func(input string, args ...string) {
		t.Helper()
		stdout, stderr, exit := runWith(strings.NewReader(input), deps{dial: rec.dial}, append([]string{"--json"}, args...)...)
		var env output.Envelope
		if exit != core.ExitInvalidInput || rec.count() != 0 || json.Unmarshal([]byte(stdout), &env) != nil || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput || stderr == "" {
			t.Fatalf("args=%q input=%q exit=%d calls=%d out=%s err=%s", args, input, exit, rec.count(), stdout, stderr)
		}
		if input != "" && !strings.Contains(env.Error.Message, "第 3 行") {
			t.Fatalf("缺少首个坏行的物理行号：%+v", env.Error)
		}
	}
	for _, host := range []string{
		"[localhost]", "[127.0.0.1]", "[no::ip]", "[fe80::1%]", "[::1%eth0%foo]", "[::1%a:b]", "[::1%bad/zone]", "[::1", "::1]",
		"127.0.0.256", "127.0.0.01", "10.1.1.0/24", "a..test", "-bad.test", "bad-.test", "foo:bar",
		"tcp://localhost", "udp://127.0.0.1", "a@b", "a\\b", "a b",
		"a\tb", "a\nb", "a\x00b", "a\ufeffb", "a\xffb", "a*.test", "host?", "#web", "bad%eth0",
	} {
		check("", "--", host+":80")
		check("", "--", host, "80")
		check("127.0.0.1:1\r\n\n"+host+":80\nbad\n", "-")
	}
	for _, target := range []string{"127.0.0.1 :80", "127.0.0.1: 80", "::1:80", "[::1]80", "udp:localhost:80"} {
		check("", target)
	}
	for _, port := range []string{"", "+80", "１２", "0", "65536", "1-2", "tcp", "80/udp", "0x50"} {
		check("", "host", port)
		check("", "host:"+port)
		check("127.0.0.1:1\r\n\nhost:"+port+"\nbad\n", "-")
	}
	check("", "[::1]", "80")
	check("", "--udp", "udp://127.0.0.1:80")
}

func TestBatchLimitNeverDials(t *testing.T) {
	rec := &dialRecorder{}
	out, errb, exit := runWith(strings.NewReader(strings.Repeat("127.0.0.1:1\n", 65537)), deps{dial: rec.dial}, "--json", "-")
	var env output.Envelope
	if exit != core.ExitUnreachable || rec.count() != 0 || json.Unmarshal([]byte(out), &env) != nil || env.Error == nil || env.Error.Code != core.CodeIOError || env.Result != nil || !strings.Contains(errb, "65536") {
		t.Fatalf("exit=%d calls=%d out=%s err=%s", exit, rec.count(), out, errb)
	}
}

func TestBatchInterruptWhileReading(t *testing.T) {
	t.Run("io.Pipe", func(t *testing.T) {
		r, w := io.Pipe()
		assertReadInterrupt(t, r, w, os.Interrupt, core.ExitInterrupted)
	})
	t.Run("os.Pipe", func(t *testing.T) {
		r, w, err := os.Pipe()
		if err != nil {
			t.Fatal(err)
		}
		assertReadInterrupt(t, r, w, os.Interrupt, core.ExitInterrupted)
	})
}

func assertReadInterrupt(t *testing.T, r io.ReadCloser, w io.WriteCloser, sig os.Signal, want int) {
	t.Helper()
	defer r.Close()
	defer w.Close()
	signals := make(chan os.Signal, 1)
	rec := &dialRecorder{}
	var out, errb bytes.Buffer
	done := make(chan int, 1)
	go func() {
		done <- run([]string{"--json", "-"}, &out, &errb, r, false, deps{dial: rec.dial, signals: signals})
	}()
	// 保留写端不发送 EOF。预检已开始但还没有完整清单。
	wrote := make(chan error, 1)
	go func() {
		_, err := io.WriteString(w, "127.0.0.1:1\n"+strings.Repeat(" \n", 131072))
		wrote <- err
	}()
	select {
	case e := <-wrote:
		if e != nil {
			t.Fatal(e)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("清单读取没有开始")
	}
	signals <- sig
	select {
	case exit := <-done:
		if exit != want || rec.count() != 0 || out.Len() != 0 || errb.Len() != 0 {
			t.Fatalf("读取中断：exit=%d calls=%d out=%q err=%q", exit, rec.count(), out.String(), errb.String())
		}
	case <-time.After(5 * time.Second):
		t.Fatal("慢管道取消超时")
	}
}
