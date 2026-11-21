package core

import (
	"bytes"
	"context"
	"errors"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

func TestProbeFileExistsAndContains(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "ready.txt")
	if err := os.WriteFile(p, []byte("hello Application started\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	r := probeFile(context.Background(), p, "")
	if !r.OK || r.Message != "exists" {
		t.Fatalf("exists: %+v", r)
	}
	r = probeFile(context.Background(), p, "Application started")
	if !r.OK || r.Message != "contains" {
		t.Fatalf("contains: %+v", r)
	}
	r = probeFile(context.Background(), p, "nope")
	if r.OK || r.Message != "missing substring" {
		t.Fatalf("missing: %+v", r)
	}
	r = probeFile(context.Background(), filepath.Join(dir, "nope"), "")
	if r.OK || r.Message != "not found" {
		t.Fatalf("missing file: %+v", r)
	}
}

func TestProbeFileEmptyConvention(t *testing.T) {
	dir := t.TempDir()
	empty := filepath.Join(dir, "empty.txt")
	if err := os.WriteFile(empty, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	r := probeFile(context.Background(), empty, "")
	if !r.OK || !r.Empty || r.Message != "exists" {
		t.Fatalf("0 字节普通文件正向仍 exists：%+v", r)
	}
	full := filepath.Join(dir, "full.txt")
	if err := os.WriteFile(full, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	r = probeFile(context.Background(), full, "")
	if !r.OK || r.Empty {
		t.Fatalf("非空文件不应标 Empty：%+v", r)
	}
	r = probeFile(context.Background(), dir, "")
	if !r.OK || r.Empty {
		t.Fatalf("目录不算空文件：%+v", r)
	}
}

func TestProbeFileContainsWindowTail(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "big.log")
	f, err := os.Create(p)
	if err != nil {
		t.Fatal(err)
	}
	// 前部填充超过 1MiB，针在尾部。
	chunk := bytes.Repeat([]byte("x"), 64*1024)
	written := 0
	for written < contentWindow+1024 {
		n, werr := f.Write(chunk)
		if werr != nil {
			t.Fatal(werr)
		}
		written += n
	}
	if _, err := f.WriteString("NEEDLE-AT-TAIL"); err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	r := probeFile(context.Background(), p, "NEEDLE-AT-TAIL")
	if !r.OK {
		t.Fatalf("尾部窗口应命中：%+v", r)
	}
	r = probeFile(context.Background(), p, "NEEDLE-AT-HEAD")
	if r.OK {
		t.Fatalf("头部超出窗口不应命中：%+v", r)
	}
}

func TestProbeFileContainsCRLFAndLF(t *testing.T) {
	dir := t.TempDir()
	lf := filepath.Join(dir, "lf.txt")
	crlf := filepath.Join(dir, "crlf.txt")
	if err := os.WriteFile(lf, []byte("a\nb\nready"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(crlf, []byte("a\r\nb\r\nready"), 0o644); err != nil {
		t.Fatal(err)
	}
	if r := probeFile(context.Background(), lf, "a\nb"); !r.OK {
		t.Fatalf("LF 子串：%+v", r)
	}
	if r := probeFile(context.Background(), crlf, "a\r\nb"); !r.OK {
		t.Fatalf("CRLF 子串：%+v", r)
	}
	if r := probeFile(context.Background(), crlf, "a\nb"); r.OK {
		t.Fatalf("CRLF 文件不应被 LF 子串命中（不做换行规范化）")
	}
}

func TestProbeFileWindowsSeparators(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 路径分隔符")
	}
	dir := t.TempDir()
	p := filepath.Join(dir, "x.txt")
	if err := os.WriteFile(p, []byte("ok"), 0o644); err != nil {
		t.Fatal(err)
	}
	slash := strings.ReplaceAll(p, `\`, `/`)
	if r := probeFile(context.Background(), slash, ""); !r.OK {
		t.Fatalf("/ 分隔符应成功：%+v path=%s", r, slash)
	}
	if r := probeFile(context.Background(), p, ""); !r.OK {
		t.Fatalf(`\ 分隔符应成功：%+v`, r)
	}
}

func TestProbeTCPLocal(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	r := probeTCP(ctx, ln.Addr().String())
	if !r.OK {
		t.Fatalf("应连上本地监听：%+v", r)
	}
	r = probeTCP(ctx, "127.0.0.1:1")
	if r.OK {
		t.Fatalf("关闭端口不应成功：%+v", r)
	}
}

func TestProbeHTTPHttptest(t *testing.T) {
	ready := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodGet {
			t.Errorf("方法应为 GET，得到 %s", r.Method)
		}
		w.WriteHeader(http.StatusOK)
		_, _ = w.Write([]byte(`{"ok":true}`))
	}))
	defer ready.Close()
	redir := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, ready.URL, http.StatusFound)
	}))
	defer redir.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	r := probeHTTP(ctx, ready.URL, "", nil, false, "", nil)
	if !r.OK || !strings.Contains(r.Message, "status 200") {
		t.Fatalf("2xx：%+v", r)
	}
	r = probeHTTP(ctx, ready.URL, `"ok":true`, nil, false, "", nil)
	if !r.OK {
		t.Fatalf("contains：%+v", r)
	}
	r = probeHTTP(ctx, ready.URL, "nope", nil, false, "", nil)
	if r.OK {
		t.Fatalf("缺子串应失败：%+v", r)
	}
	r = probeHTTP(ctx, ready.URL, "", []int{204}, false, "", nil)
	if r.OK {
		t.Fatalf("期望 204 对 200 应失败：%+v", r)
	}
	r = probeHTTP(ctx, redir.URL, "", nil, false, "", nil)
	if r.OK {
		t.Fatalf("不跟随重定向，3xx 默认不算满足：%+v", r)
	}
	r = probeHTTP(ctx, redir.URL, "", []int{302}, false, "", nil)
	if !r.OK {
		t.Fatalf("expect-status 302 应满足：%+v", r)
	}
}

func TestProbeHTTPMethodAndHeaders(t *testing.T) {
	var gotMethod string
	var gotHeader string
	var gotDup []string
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		gotMethod = r.Method
		gotHeader = r.Header.Get("X-Waitx")
		gotDup = r.Header.Values("X-Dup")
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()

	r := probeHTTP(ctx, srv.URL, "", nil, false, http.MethodHead, []HTTPHeader{
		{Name: "X-Waitx", Value: "1"},
		{Name: "X-Dup", Value: "a"},
		{Name: "X-Dup", Value: "b"},
	})
	if !r.OK {
		t.Fatalf("HEAD 2xx：%+v", r)
	}
	if gotMethod != http.MethodHead {
		t.Errorf("方法应为 HEAD，得到 %s", gotMethod)
	}
	if gotHeader != "1" {
		t.Errorf("X-Waitx=%q", gotHeader)
	}
	if len(gotDup) != 2 || gotDup[0] != "a" || gotDup[1] != "b" {
		t.Errorf("同名头应全部发送：%v", gotDup)
	}

	r = probeHTTP(ctx, srv.URL, "needle", nil, false, http.MethodHead, nil)
	if r.OK {
		t.Fatalf("HEAD 空体 --contains 不应满足：%+v", r)
	}
}

func TestProbeHTTPBasicAuth(t *testing.T) {
	const user, pass = "waitx", "s3cr3t-waitx-pw"
	var gotAuth string
	var gotUser, gotPass string
	var gotOK bool
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		gotAuth = r.Header.Get("Authorization")
		gotUser, gotPass, gotOK = r.BasicAuth()
		if !gotOK || gotUser != user || gotPass != pass {
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		w.WriteHeader(http.StatusOK)
	}))
	defer srv.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()

	r := probeHTTPAuth(ctx, srv.URL, "", nil, false, "", nil, user, pass)
	if !r.OK {
		t.Fatalf("正确 Basic 应满足：%+v", r)
	}
	if !strings.HasPrefix(gotAuth, "Basic ") {
		t.Errorf("Authorization=%q", gotAuth)
	}
	if !gotOK || gotUser != user || gotPass != pass {
		t.Errorf("BasicAuth user=%q pass=%q ok=%v", gotUser, gotPass, gotOK)
	}
	if strings.Contains(r.Message, pass) || strings.Contains(r.Verbose, pass) || strings.Contains(r.Detail, pass) {
		t.Errorf("探测结果不得含明文密码：%+v", r)
	}
	if !strings.Contains(r.Verbose, "basic user "+user) {
		t.Errorf("verbose 可打 username：%q", r.Verbose)
	}

	gotAuth, gotUser, gotPass, gotOK = "", "", "", false
	r = probeHTTP(ctx, srv.URL, "", nil, false, "", nil)
	if r.OK || r.Message != "status 401" {
		t.Fatalf("无 --user 应对 401 不满足：%+v", r)
	}
	if gotOK {
		t.Errorf("无凭证不应解析出 BasicAuth")
	}

	gotAuth = ""
	r = probeHTTPAuth(ctx, srv.URL, "", nil, false, http.MethodHead, []HTTPHeader{{Name: "X-Waitx", Value: "1"}}, user, pass)
	if !r.OK {
		t.Fatalf("HEAD + Basic 应满足：%+v", r)
	}
}

func TestProbePidSelfAndMissing(t *testing.T) {
	r := probePid(context.Background(), strconv.Itoa(os.Getpid()))
	if r.OK || r.Message != "alive" {
		t.Fatalf("自身 PID 缺省应未就绪（仍在）：%+v", r)
	}
	r = probePid(context.Background(), "999999")
	if pidAlive(999999) {
		t.Skip("999999 恰好存在，跳过不存在用例")
	}
	if !r.OK || r.Message != "not found" {
		t.Fatalf("不存在 PID 缺省应就绪：%+v", r)
	}
}

func TestProbePidExitedChild(t *testing.T) {
	var cmd *exec.Cmd
	if runtime.GOOS == "windows" {
		cmd = exec.Command("cmd", "/c", "exit", "0")
	} else {
		cmd = exec.Command("true")
	}
	if err := cmd.Start(); err != nil {
		t.Fatal(err)
	}
	pid := cmd.Process.Pid
	if err := cmd.Wait(); err != nil {
		t.Fatal(err)
	}
	_ = cmd.Process.Release()
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		r := probePid(context.Background(), strconv.Itoa(pid))
		if r.OK && r.Message == "not found" {
			return
		}
		time.Sleep(20 * time.Millisecond)
	}
	t.Fatalf("已退出子进程 PID %d 应视为不存在", pid)
}

func shortUnixPath(t *testing.T) string {
	t.Helper()
	dir := filepath.Join(os.TempDir(), "wxu")
	if err := os.MkdirAll(dir, 0o700); err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(dir, strconv.FormatInt(time.Now().UnixNano()%1_000_000_000_000, 16)+".s")
	_ = os.Remove(p)
	t.Cleanup(func() { _ = os.Remove(p) })
	return p
}

func TestProbeUnixLocal(t *testing.T) {
	if !AFUNIXSupported() {
		t.Skip("本机不支持 AF_UNIX，unix 探测测试 skip（设计文档 §2.3）")
	}
	p := shortUnixPath(t)
	ln, err := net.Listen("unix", p)
	if err != nil {
		t.Fatalf("Listen unix %s：%v", p, err)
	}
	defer ln.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	r := probeUnix(ctx, p)
	if !r.OK || r.Message != "connected" {
		t.Fatalf("应连上本地 unix 套接字：%+v", r)
	}

	missing := filepath.Join(os.TempDir(), "wxu", "no-such-waitx.sock")
	_ = os.Remove(missing)
	r = probeUnix(ctx, missing)
	if r.OK {
		t.Fatalf("缺失路径不应成功：%+v", r)
	}
}

func startUDPEcho(t *testing.T, network, bind string) string {
	t.Helper()
	pc, err := net.ListenPacket(network, bind)
	if err != nil {
		t.Skipf("本机无法监听 UDP %s %s：%v", network, bind, err)
	}
	t.Cleanup(func() { _ = pc.Close() })
	go func() {
		buf := make([]byte, 2048)
		for {
			n, from, rerr := pc.ReadFrom(buf)
			if rerr != nil {
				return
			}
			_, _ = pc.WriteTo(buf[:n], from)
		}
	}()
	return pc.LocalAddr().String()
}

func TestProbeUDPLocalEchoAndClosed(t *testing.T) {
	addr := startUDPEcho(t, "udp4", "127.0.0.1:0")
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	r := probeUDP(ctx, addr)
	if !r.OK || r.Message != "replied" {
		t.Fatalf("本机 UDP 应答桩应满足：%+v", r)
	}

	r = probeUDP(ctx, "127.0.0.1:1")
	if r.OK {
		t.Fatalf("关闭 UDP 端口不应成功（不得把超时当成功）：%+v", r)
	}
	if r.Message == "" {
		t.Fatal("未满足应有 last_message")
	}
}

func TestShortenNetErrUDP(t *testing.T) {
	t.Parallel()
	if got := shortenNetErr(errors.New("read udp 127.0.0.1:9->127.0.0.1:1: wsarecvfrom: An existing connection was forcibly closed by the remote host.")); got != "port unreachable" {
		t.Fatalf("windows udp reset → %q", got)
	}
	if got := shortenNetErr(errors.New("read udp 127.0.0.1:9->127.0.0.1:1: connection refused")); got != "connection refused" {
		t.Fatalf("unix udp refused → %q", got)
	}
	if got := shortenNetErr(context.DeadlineExceeded); got != "timeout" {
		t.Fatalf("deadline → %q", got)
	}
}

type udpStubConn struct {
	writeErr error
	readFn   func([]byte) (int, error)
}

func (c udpStubConn) Read(b []byte) (int, error) {
	if c.readFn != nil {
		return c.readFn(b)
	}
	return 0, nil
}
func (c udpStubConn) Write(b []byte) (int, error) {
	if c.writeErr != nil {
		return 0, c.writeErr
	}
	return len(b), nil
}
func (udpStubConn) Close() error                     { return nil }
func (udpStubConn) LocalAddr() net.Addr              { return stubUDPAddr("127.0.0.1:9") }
func (udpStubConn) RemoteAddr() net.Addr             { return stubUDPAddr("127.0.0.1:1") }
func (udpStubConn) SetDeadline(time.Time) error      { return nil }
func (udpStubConn) SetReadDeadline(time.Time) error  { return nil }
func (udpStubConn) SetWriteDeadline(time.Time) error { return nil }

type stubUDPAddr string

func (a stubUDPAddr) Network() string { return "udp" }
func (a stubUDPAddr) String() string  { return string(a) }

func TestProbeUDPConnInjected(t *testing.T) {
	t.Parallel()
	ctx := context.Background()
	r := probeUDPConn(ctx, udpStubConn{readFn: func([]byte) (int, error) { return 0, nil }})
	if !r.OK || r.Message != "replied" {
		t.Fatalf("0 长度应答应满足：%+v", r)
	}

	r = probeUDPConn(ctx, udpStubConn{
		readFn: func([]byte) (int, error) {
			return 0, errors.New("read udp 127.0.0.1:9->127.0.0.1:1: connection refused")
		},
	})
	if r.OK || r.Message != "connection refused" {
		t.Fatalf("ICMP 拒绝应不满足：%+v", r)
	}

	tctx, cancel := context.WithTimeout(ctx, 30*time.Millisecond)
	defer cancel()
	r = probeUDPConn(tctx, udpStubConn{
		readFn: func([]byte) (int, error) {
			<-tctx.Done()
			return 0, tctx.Err()
		},
	})
	if r.OK || r.Message != "timeout" {
		t.Fatalf("超时应不满足且 last_message=timeout：%+v", r)
	}
}

func TestProbeUDPConnCancelUnblocksRead(t *testing.T) {
	client, server := net.Pipe()
	t.Cleanup(func() { _ = server.Close() })

	consumed := make(chan struct{})
	go func() {
		buf := make([]byte, 8)
		_, _ = server.Read(buf)
		close(consumed)
	}()

	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()

	done := make(chan ProbeResult, 1)
	go func() {
		done <- probeUDPConn(ctx, client)
	}()

	select {
	case <-consumed:
	case <-time.After(2 * time.Second):
		t.Fatal("对端没有读到空 UDP 载荷")
	}

	cancel()
	started := time.Now()
	select {
	case r := <-done:
		if elapsed := time.Since(started); elapsed > time.Second {
			t.Fatalf("取消后仍等到最初 deadline：%s，结果 %+v", elapsed, r)
		}
		if r.OK || r.Message != "timeout" {
			t.Fatalf("取消应立刻以 timeout 返回：%+v", r)
		}
	case <-time.After(time.Second):
		t.Fatal("取消后 Read 仍堵在最初 deadline")
	}
}

func TestProbeHTTPClosesIdleConnections(t *testing.T) {
	var mu sync.Mutex
	closed := 0
	srv := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/read-error" {
			w.Header().Set("Content-Length", "100")
			_, _ = w.Write([]byte("short"))
			return
		}
		if r.URL.Path == "/bad" {
			w.WriteHeader(http.StatusInternalServerError)
		} else {
			w.WriteHeader(http.StatusOK)
		}
		_, _ = w.Write([]byte("ok"))
	}))
	srv.Config.ConnState = func(_ net.Conn, state http.ConnState) {
		if state == http.StateClosed {
			mu.Lock()
			closed++
			mu.Unlock()
		}
	}
	srv.Start()
	t.Cleanup(srv.Close)
	if !strings.Contains(srv.URL, "127.0.0.1") {
		t.Fatalf("连接回收测试必须留在 localhost，实际 %s", srv.URL)
	}

	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()

	snap := func() int {
		mu.Lock()
		defer mu.Unlock()
		return closed
	}
	awaitClosed := func(before int) {
		t.Helper()
		deadline := time.Now().Add(2 * time.Second)
		for time.Now().Before(deadline) {
			if snap() > before {
				return
			}
			time.Sleep(10 * time.Millisecond)
		}
		t.Fatal("httptest 连接未在探测返回后关闭")
	}

	before := snap()
	r := probeHTTP(ctx, srv.URL+"/", "", nil, false, "", nil)
	if !r.OK || r.Message != "status 200" {
		t.Fatalf("成功路径：%+v", r)
	}
	awaitClosed(before)

	before = snap()
	r = probeHTTP(ctx, srv.URL+"/bad", "", nil, false, "", nil)
	if r.OK || r.Message != "status 500" {
		t.Fatalf("状态不符路径：%+v", r)
	}
	awaitClosed(before)

	before = snap()
	r = probeHTTP(ctx, srv.URL+"/", "missing", nil, false, "", nil)
	if r.OK || r.Message != "missing substring" {
		t.Fatalf("缺子串路径：%+v", r)
	}
	awaitClosed(before)

	before = snap()
	r = probeHTTP(ctx, srv.URL+"/read-error", "", nil, false, "", nil)
	if r.OK || r.Message != "unexpected EOF" {
		t.Fatalf("读响应失败路径：%+v", r)
	}
	awaitClosed(before)

	srv.Close()
	r = probeHTTP(ctx, srv.URL+"/", "", nil, false, "", nil)
	if r.OK || r.Message == "" {
		t.Fatalf("拨号错误路径：%+v", r)
	}
	r = probeHTTP(ctx, "://invalid", "", nil, false, "", nil)
	if r.OK || r.Message == "" {
		t.Fatalf("请求构造错误路径：%+v", r)
	}
}
