//go:build unix

package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"os/signal"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

// 用独立子进程验证返回后默认 SIGPIPE 处置确实恢复，不能只检查 signal.Ignored。
func TestExec_PrecheckRestoresSIGPIPE(t *testing.T) {
	if mode := os.Getenv("DNSX_TEST_RESTORE_PIPE"); mode != "" {
		var args []string
		if err := json.Unmarshal([]byte(os.Getenv("DNSX_TEST_RESTORE_ARGS")), &args); err != nil {
			t.Fatal(err)
		}
		var w io.Writer = io.Discard
		if mode == "closed" {
			w = os.Stdout
		}
		code := run(args, w, os.Stderr, strings.NewReader(""), false, core.Lookups{}, nil)
		fmt.Fprintf(os.Stderr, "returned=%d\n", code)
		// 此时再写断开的 fd 1，必须由默认 SIGPIPE 终止，而非仍被 Notify 吞掉。
		_, _ = os.Stdout.Write([]byte("after return\n"))
		os.Exit(99)
	}
	cases := [][]string{
		{"--nope", "--json", "-"},
		{"--json", "--jobs", "0", "-"},
		{"--json", "--repeat", "2", "-"},
		{"--json", "-"},
	}
	for i, args := range cases {
		for _, mode := range []string{"open", "closed"} {
			t.Run(fmt.Sprintf("%d/%s", i, mode), func(t *testing.T) {
				encoded, err := json.Marshal(args)
				if err != nil {
					t.Fatal(err)
				}
				ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
				defer cancel()
				cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestExec_PrecheckRestoresSIGPIPE$")
				cmd.Env = append(os.Environ(), "DNSX_TEST_RESTORE_PIPE="+mode, "DNSX_TEST_RESTORE_ARGS="+string(encoded))
				r, w, err := os.Pipe()
				if err != nil {
					t.Fatal(err)
				}
				defer w.Close()
				if err := r.Close(); err != nil {
					t.Fatal(err)
				}
				cmd.Stdout = w
				var errb bytes.Buffer
				cmd.Stderr = &errb
				err = cmd.Run()
				if ctx.Err() != nil || cmd.ProcessState == nil {
					t.Fatalf("子进程未完成：%v %v", ctx.Err(), err)
				}
				status := cmd.ProcessState.Sys().(syscall.WaitStatus)
				want := 2
				if i == 1 || i == 3 {
					want = 3
				}
				if mode == "closed" {
					want = 1
				}
				if !status.Signaled() || status.Signal() != syscall.SIGPIPE || !strings.Contains(errb.String(), fmt.Sprintf("returned=%d\n", want)) {
					t.Fatalf("SIGPIPE 未恢复或返回码错误：status=%v err=%v stderr=%q", status, err, errb.String())
				}
				t.Logf("args=%q mode=%s signal=%s stderr=%q", args, mode, status.Signal(), errb.String())
			})
		}
	}
}

func TestExec_PrecheckPreservesSIGPIPE(t *testing.T) {
	if mode := os.Getenv("DNSX_TEST_EXISTING_PIPE"); mode != "" {
		var args []string
		if err := json.Unmarshal([]byte(os.Getenv("DNSX_TEST_RESTORE_ARGS")), &args); err != nil {
			t.Fatal(err)
		}
		ch := make(chan os.Signal, 1)
		if mode == "ignored" {
			signal.Ignore(syscall.SIGPIPE)
		} else {
			signal.Notify(ch, syscall.SIGPIPE)
			defer signal.Stop(ch)
		}
		if code := run(args, os.Stdout, os.Stderr, strings.NewReader(""), false, core.Lookups{}, nil); code != 1 {
			t.Fatalf("closed stdout exit=%d", code)
		}
		if mode == "ignored" && !signal.Ignored(syscall.SIGPIPE) {
			t.Fatal("原 SIGPIPE ignore 被改变")
		}
		if _, err := os.Stdout.Write([]byte("after return\n")); !errors.Is(err, syscall.EPIPE) {
			t.Fatalf("after return write=%v", err)
		}
		if mode == "notified" {
			select {
			case <-ch:
			case <-time.After(time.Second):
				t.Fatal("原 SIGPIPE Notify 未保留")
			}
		}
		fmt.Fprintln(os.Stderr, "preserved="+mode)
		// 不让测试框架在恢复信号处置后向断管 stdout 写 PASS。
		os.Exit(0)
	}
	for _, mode := range []string{"ignored", "notified"} {
		for i, args := range [][]string{{"--nope", "--json", "-"}, {"--json", "--jobs", "0", "-"}, {"--json", "-"}} {
			t.Run(fmt.Sprintf("%s/%d", mode, i), func(t *testing.T) {
				encoded, err := json.Marshal(args)
				if err != nil {
					t.Fatal(err)
				}
				ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
				defer cancel()
				cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestExec_PrecheckPreservesSIGPIPE$")
				cmd.Env = append(os.Environ(), "DNSX_TEST_EXISTING_PIPE="+mode, "DNSX_TEST_RESTORE_ARGS="+string(encoded))
				r, w, err := os.Pipe()
				if err != nil {
					t.Fatal(err)
				}
				defer w.Close()
				if err := r.Close(); err != nil {
					t.Fatal(err)
				}
				cmd.Stdout = w
				var errb bytes.Buffer
				cmd.Stderr = &errb
				if err := cmd.Run(); err != nil || ctx.Err() != nil || !strings.Contains(errb.String(), "preserved="+mode) {
					t.Fatalf("原处理未保留：err=%v deadline=%v stderr=%q", err, ctx.Err(), errb.String())
				}
				t.Logf("args=%q mode=%s exit=%d stderr=%q", args, mode, cmd.ProcessState.ExitCode(), errb.String())
			})
		}
	}
}

func TestExec_SigTermDuringLastUDPRead(t *testing.T) {
	testExecSignalDuringHold(t, "udp", syscall.SIGTERM, 143)
}

func TestExec_SigIntDuringLastUDPRead(t *testing.T) {
	testExecSignalDuringHold(t, "udp", syscall.SIGINT, 130)
}

func TestExec_SigTermDuringTCPRead(t *testing.T) {
	testExecSignalDuringHold(t, "tcp", syscall.SIGTERM, 143)
}

func TestExec_SigIntDuringTCPRead(t *testing.T) {
	testExecSignalDuringHold(t, "tcp", syscall.SIGINT, 130)
}

func testExecSignalDuringHold(t *testing.T, network string, sig os.Signal, want int) {
	t.Helper()
	bin := buildDnsx(t)
	seen := make(chan string, 8)
	var mu sync.Mutex
	var got []string
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		qname := ""
		if len(r.Question) > 0 {
			qname = r.Question[0].Name
		}
		netw := "udp"
		if w.LocalAddr() == nil || w.LocalAddr().Network() != "udp" {
			netw = "tcp"
		}
		label := netw + " " + qname
		mu.Lock()
		got = append(got, label)
		mu.Unlock()
		select {
		case seen <- label:
		default:
		}
		if strings.Contains(qname, "hold.") {
			if network == "tcp" && netw == "udp" {
				m := new(dns.Msg)
				m.SetReply(r)
				m.Truncated = true
				_ = w.WriteMsg(m)
			}
			return
		}
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	args := []string{"--json", "--type", "A", "--timeout", "3s", "--server", addr}
	stdin := "hold.dnsx-stub.test\n"
	if network == "udp" {
		stdin = "dnsx-stub.test\nhold.dnsx-stub.test\ndnsx-stub.test\n"
		args = append(args, "-")
	} else {
		args = append(args, "hold.dnsx-stub.test")
	}
	cmd := exec.Command(bin, args...)
	if network == "udp" {
		cmd.Stdin = strings.NewReader(stdin)
	}
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	start := time.Now()
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	wantPrefix := network + " "
	timer := time.NewTimer(2 * time.Second)
	defer timer.Stop()
	for {
		select {
		case label := <-seen:
			if strings.HasPrefix(label, wantPrefix) && strings.Contains(label, "hold.") {
				goto signaled
			}
		case <-timer.C:
			mu.Lock()
			snap := append([]string(nil), got...)
			mu.Unlock()
			_ = cmd.Process.Kill()
			t.Fatalf("未看到 %s 静默查询：%v", network, snap)
		}
	}
signaled:
	if err := cmd.Process.Signal(sig); err != nil {
		t.Fatal(err)
	}
	waitErr := cmd.Wait()
	t.Logf("args=%q signal=%s exit=%d stdout=%q stderr=%q", args, sig, cmd.ProcessState.ExitCode(), out.String(), errb.String())
	elapsed := time.Since(start)
	ee, ok := waitErr.(*exec.ExitError)
	if !ok || ee.ExitCode() != want {
		t.Fatalf("%s 应退出 %d，得到 %v out=%q err=%q", sig, want, waitErr, out.String(), errb.String())
	}
	if elapsed >= 2*time.Second {
		t.Fatalf("%s 不得等满 3s 超时，耗时 %s", sig, elapsed)
	}
	mu.Lock()
	snap := append([]string(nil), got...)
	mu.Unlock()
	if len(snap) == 0 || !strings.Contains(snap[len(snap)-1], "hold.") {
		t.Fatalf("取消后不得查询后项：%v", snap)
	}
}

func TestExec_BrokenStdoutBeforeStart(t *testing.T) {
	bin := buildDnsx(t)
	var queries sync.Mutex
	var n int
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		queries.Lock()
		n++
		queries.Unlock()
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	r, w, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	if err := r.Close(); err != nil {
		t.Fatal(err)
	}
	cmd := exec.Command(bin, "--json", "--type", "A", "--server", addr, "-")
	cmd.Stdin = strings.NewReader("dnsx-stub.test\ndnsx-stub.test\n")
	cmd.Stdout = w
	var errb bytes.Buffer
	cmd.Stderr = &errb
	if err := cmd.Start(); err != nil {
		w.Close()
		t.Fatal(err)
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	waitErr := waitOwnProcess(t, cmd)
	ee, ok := waitErr.(*exec.ExitError)
	if !ok || ee.ExitCode() != 1 {
		t.Fatalf("断管应退出 1，得到 %v stderr=%q", waitErr, errb.String())
	}
	if status, ok := cmd.ProcessState.Sys().(syscall.WaitStatus); ok && status.Signaled() {
		t.Fatalf("不得被信号杀死：%s", status.Signal())
	}
	if !strings.Contains(errb.String(), "io_error") {
		t.Fatalf("stderr=%q", errb.String())
	}
	queries.Lock()
	defer queries.Unlock()
	if n != 1 {
		t.Fatalf("写失败后不得查询第二项，queries=%d", n)
	}
}

const pipeWaitLimit = 3 * time.Second

// waitOwnProcess 等待本次启动的子进程。超时只杀掉这个进程，不碰同机其它进程。
func waitOwnProcess(t *testing.T, cmd *exec.Cmd) error {
	t.Helper()
	done := make(chan error, 1)
	go func() {
		done <- cmd.Wait()
	}()
	timer := time.NewTimer(pipeWaitLimit)
	defer timer.Stop()
	select {
	case err := <-done:
		return err
	case <-timer.C:
		if cmd.Process != nil {
			_ = cmd.Process.Kill()
		}
		<-done
		t.Fatalf("自建子进程超过 %s 未退出", pipeWaitLimit)
		return nil
	}
}

func assertChildStatus(t *testing.T, cmd *exec.Cmd, waitErr error, want int) {
	t.Helper()
	if cmd.ProcessState == nil {
		t.Fatalf("子进程没有 ProcessState，wait=%v", waitErr)
	}
	status, ok := cmd.ProcessState.Sys().(syscall.WaitStatus)
	if !ok {
		t.Fatalf("缺少 WaitStatus，wait=%v", waitErr)
	}
	if status.Signaled() {
		sig := status.Signal()
		t.Fatalf("子进程被信号 %s 杀死（shell 常把它记成 %d，不能把包装脚本的退出码当成结果）；wait=%v", sig, 128+int(sig), waitErr)
	}
	if !status.Exited() || status.ExitStatus() != want {
		t.Fatalf("退出状态=%d，期望 %d；wait=%v", status.ExitStatus(), want, waitErr)
	}
}

// runBatchPipe 用真实匿名管道跑批处理。断管时父端先关读端，启动后再释放自己的写端。
// 直接 exec 子进程，不用 shell 管道，避免包装命令把 141 或 0 当成 dnsx 的结果。
func runBatchPipe(t *testing.T, bin, addr string, stdin io.Reader, jsonMode, broken bool, extra []string) (stdout, stderr string, cmd *exec.Cmd, waitErr error) {
	t.Helper()
	r, w, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	args := []string{"--type", "A", "--timeout", "1s", "--server", addr}
	if jsonMode {
		args = append(args, "--json")
	}
	args = append(args, extra...)
	args = append(args, "-")
	cmd = exec.Command(bin, args...)
	cmd.Stdin = stdin
	var errb bytes.Buffer
	cmd.Stderr = &errb
	if broken {
		if err := r.Close(); err != nil {
			_ = w.Close()
			t.Fatal(err)
		}
		r = nil
	}
	cmd.Stdout = w
	if err := cmd.Start(); err != nil {
		if r != nil {
			_ = r.Close()
		}
		_ = w.Close()
		t.Fatal(err)
	}
	if err := w.Close(); err != nil {
		if r != nil {
			_ = r.Close()
		}
		if cmd.Process != nil {
			_ = cmd.Process.Kill()
		}
		t.Fatal(err)
	}
	waitErr = waitOwnProcess(t, cmd)
	if r != nil {
		var buf bytes.Buffer
		if _, rerr := buf.ReadFrom(r); rerr != nil {
			_ = r.Close()
			t.Fatal(rerr)
		}
		if err := r.Close(); err != nil {
			t.Fatal(err)
		}
		stdout = buf.String()
	}
	stderr = errb.String()
	return stdout, stderr, cmd, waitErr
}

func TestExec_BatchPrecheckPipes(t *testing.T) {
	bin := buildDnsx(t)
	var mu sync.Mutex
	var queries int
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		mu.Lock()
		queries++
		mu.Unlock()
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	dirStdin := func(t *testing.T) io.Reader {
		t.Helper()
		f, err := os.Open(t.TempDir())
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { _ = f.Close() })
		return f
	}
	text := func(s string) func(*testing.T) io.Reader {
		return func(*testing.T) io.Reader { return strings.NewReader(s) }
	}

	cases := []struct {
		name    string
		json    bool
		broken  bool
		extra   []string
		stdin   func(*testing.T) io.Reader
		want    int
		queries int
		has     []string
		lacks   []string
		code    string
	}{
		{
			name: "json empty closed", json: true, broken: true,
			stdin: text(""), want: 1, queries: 0,
			has: []string{"没有有效主机名", "输出错误（io_error）"},
		},
		{
			name: "json nbsp closed", json: true, broken: true,
			stdin: text("ok.test\nbad\u00a0name\n"), want: 1, queries: 0,
			has: []string{"含空白", "输出错误（io_error）"},
		},
		{
			name: "json empty open", json: true, broken: false,
			stdin: text(""), want: core.ExitInvalidInput, queries: 0,
			has: []string{"没有有效主机名"}, lacks: []string{"输出错误"},
			code: core.CodeInvalidInput,
		},
		{
			name: "json nbsp open", json: true, broken: false,
			stdin: text("ok.test\nbad\u00a0name\n"), want: core.ExitInvalidInput, queries: 0,
			has: []string{"含空白"}, lacks: []string{"输出错误"},
			code: core.CodeInvalidInput,
		},
		{
			name: "human empty closed", json: false, broken: true,
			stdin: text(""), want: core.ExitInvalidInput, queries: 0,
			has: []string{"没有有效主机名"}, lacks: []string{"输出错误"},
		},
		{
			name: "human nbsp closed", json: false, broken: true,
			stdin: text("ok.test\nbad\u00a0name\n"), want: core.ExitInvalidInput, queries: 0,
			has: []string{"含空白"}, lacks: []string{"输出错误"},
		},
		{
			name: "json read error open", json: true, broken: false,
			stdin: dirStdin, want: core.ExitNo, queries: 0,
			has: []string{"读取 stdin 失败"}, lacks: []string{"输出错误"},
			code: core.CodeIOError,
		},
		{
			name: "json read error closed", json: true, broken: true,
			stdin: dirStdin, want: core.ExitNo, queries: 0,
			has: []string{"读取 stdin 失败", "输出错误（io_error）"},
		},
		{
			name: "human read error closed", json: false, broken: true,
			stdin: dirStdin, want: core.ExitNo, queries: 0,
			has: []string{"读取 stdin 失败"}, lacks: []string{"输出错误"},
		},
		{
			name: "json repeat closed", json: true, broken: true,
			extra: []string{"--repeat", "2"}, stdin: text("dnsx-stub.test\n"),
			want: core.ExitNo, queries: 0,
			has: []string{"不能与", "输出错误（io_error）"},
		},
		{
			name: "json repeat open", json: true, broken: false,
			extra: []string{"--repeat", "2"}, stdin: text("dnsx-stub.test\n"),
			want: core.ExitUsage, queries: 0,
			has: []string{"不能与"}, lacks: []string{"输出错误"},
			code: core.CodeUsageError,
		},
		{
			name: "human valid closed", json: false, broken: true,
			stdin: text("dnsx-stub.test\ndnsx-stub.test\n"),
			want:  core.ExitNo, queries: 1,
			has: []string{"输出错误（io_error）"},
		},
	}

	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			mu.Lock()
			queries = 0
			mu.Unlock()
			stdout, stderr, cmd, waitErr := runBatchPipe(t, bin, addr, c.stdin(t), c.json, c.broken, c.extra)
			assertChildStatus(t, cmd, waitErr, c.want)
			for _, frag := range c.has {
				if !strings.Contains(stderr, frag) {
					t.Fatalf("stderr 缺少 %q：%q\nstdout=%q", frag, stderr, stdout)
				}
			}
			for _, frag := range c.lacks {
				if strings.Contains(stderr, frag) {
					t.Fatalf("stderr 不应含 %q：%q", frag, stderr)
				}
			}
			if c.code != "" {
				var env output.Envelope
				if err := json.Unmarshal([]byte(stdout), &env); err != nil {
					t.Fatalf("json: %v\n%s", err, stdout)
				}
				if env.Version != core.Version || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.code {
					t.Fatalf("env=%+v", env)
				}
			}
			mu.Lock()
			got := queries
			mu.Unlock()
			if got != c.queries {
				t.Fatalf("stub 请求数=%d，期望 %d；stderr=%q", got, c.queries, stderr)
			}
		})
	}
}
