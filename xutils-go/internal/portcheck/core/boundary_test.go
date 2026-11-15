package core

import (
	"context"
	"errors"
	"io"
	"net"
	"runtime"
	"sync"
	"testing"
	"time"
)

// closeSpy 记录真实连接是否被关闭。期望值由测试自行断言，不经过 Check 生成。
type closeSpy struct {
	net.Conn
	once sync.Once
	ch   chan struct{}
}

func (c *closeSpy) Close() error {
	c.once.Do(func() { close(c.ch) })
	return c.Conn.Close()
}

func mustTarget(t *testing.T, addr net.Addr) Target {
	t.Helper()
	host, port, err := net.SplitHostPort(addr.String())
	if err != nil {
		t.Fatal(err)
	}
	tg, perr := ParseHostAndPort(host, port)
	if perr != nil {
		t.Fatal(perr)
	}
	return tg
}

func TestUDPCancelClosesConnBeforeDeadline(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	addr := pc.LocalAddr().String()
	target := mustTarget(t, pc.LocalAddr())

	// 先拨一次，让 net poller 起来，避免把运行时 goroutine 算进泄漏。
	warm, werr := net.Dial("udp4", addr)
	if werr != nil {
		t.Fatal(werr)
	}
	_ = warm.Close()
	runtime.GC()
	runtime.Gosched()
	baseG := runtime.NumGoroutine()

	received := make(chan int, 1)
	serveErr := make(chan error, 1)
	go func() {
		buf := make([]byte, 64)
		if derr := pc.SetReadDeadline(time.Now().Add(3 * time.Second)); derr != nil {
			serveErr <- derr
			return
		}
		n, _, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			serveErr <- rerr
			return
		}
		received <- n
	}()

	closed := make(chan struct{})
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	done := make(chan Outcome, 1)
	go func() {
		done <- Check(ctx, Options{
			Target:  target,
			Timeout: 3 * time.Second,
			Network: "udp4",
			Dial: func(dctx context.Context, network, address string) (net.Conn, error) {
				if network != "udp4" || address != addr {
					return nil, errors.New("dial target mismatch")
				}
				var d net.Dialer
				c, derr := d.DialContext(dctx, network, address)
				if derr != nil {
					return nil, derr
				}
				return &closeSpy{Conn: c, ch: closed}, nil
			},
		})
	}()

	var n int
	select {
	case n = <-received:
	case serr := <-serveErr:
		t.Fatalf("夹具未收到探测包：%v", serr)
	case <-time.After(3 * time.Second):
		t.Fatal("夹具未在 3s 内收到探测包")
	}
	if n != 0 {
		t.Fatalf("只允许一次 0 字节 UDP 载荷，对端读到 %d 字节", n)
	}

	cancel()

	select {
	case <-closed:
	case <-time.After(800 * time.Millisecond):
		t.Fatal("context 取消后连接未关闭，UDP Read 仍阻塞到原 deadline")
	}

	var out Outcome
	select {
	case out = <-done:
	case <-time.After(800 * time.Millisecond):
		t.Fatal("context 取消后 Check 未返回")
	}
	if out.ExitCode != 130 {
		t.Fatalf("取消退出码=%d，期望 130", out.ExitCode)
	}
	if out.ExitCode == 124 {
		t.Fatal("取消不得占用 124")
	}
	if out.Report == nil || out.Report.Reachable {
		t.Fatal("取消不得报 reachable")
	}
	if out.Report.LastMessage != "interrupted" {
		t.Fatalf("last_message=%q，期望 interrupted", out.Report.LastMessage)
	}
	if out.Report.ElapsedMs > 2000 {
		t.Fatalf("elapsed_ms=%v，取消后仍接近原 3s deadline", out.Report.ElapsedMs)
	}

	extra := make([]byte, 64)
	_ = pc.SetReadDeadline(time.Now().Add(100 * time.Millisecond))
	if _, _, rerr := pc.ReadFrom(extra); rerr == nil {
		t.Fatal("取消后又发出了 UDP 数据报")
	}

	if cerr := pc.Close(); cerr != nil {
		t.Fatal(cerr)
	}
	again, aerr := net.ListenPacket("udp4", addr)
	if aerr != nil {
		t.Fatalf("listener 关闭后端口未释放：%v", aerr)
	}
	_ = again.Close()

	deadline := time.Now().Add(500 * time.Millisecond)
	for runtime.NumGoroutine() > baseG && time.Now().Before(deadline) {
		runtime.Gosched()
	}
	if got := runtime.NumGoroutine(); got > baseG {
		t.Fatalf("goroutine 泄漏：基线 %d，结束 %d", baseG, got)
	}
}

func TestUDPSilenceIsTimeoutNotSuccess(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()

	gotN := make(chan int, 1)
	go func() {
		buf := make([]byte, 64)
		_ = pc.SetReadDeadline(time.Now().Add(2 * time.Second))
		n, _, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			gotN <- -1
			return
		}
		gotN <- n
	}()

	const budget = 300 * time.Millisecond
	start := time.Now()
	out := Check(context.Background(), Options{
		Target:  mustTarget(t, pc.LocalAddr()),
		Timeout: budget,
		Network: "udp4",
	})
	elapsed := time.Since(start)

	if out.ExitCode != 1 {
		t.Fatalf("无应答退出码=%d，期望 1", out.ExitCode)
	}
	if out.ExitCode == 124 {
		t.Fatal("单次探测超时不得占用 124")
	}
	if out.Err == nil || out.Err.Code != "unreachable" {
		t.Fatalf("error=%+v", out.Err)
	}
	if out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "timeout" {
		t.Fatalf("report=%+v", out.Report)
	}
	if elapsed < 250*time.Millisecond || elapsed > time.Second {
		t.Fatalf("墙钟 %s 未落在单次超时预算内", elapsed)
	}

	select {
	case n := <-gotN:
		if n != 0 {
			t.Fatalf("静默探测仍应只发 0 字节，读到 %d", n)
		}
	case <-time.After(time.Second):
		t.Fatal("夹具未观察到探测包")
	}
}

func TestUDPTimeoutCoversDialWriteRead(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()

	gotN := make(chan int, 1)
	go func() {
		buf := make([]byte, 64)
		_ = pc.SetReadDeadline(time.Now().Add(3 * time.Second))
		n, _, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			gotN <- -1
			return
		}
		gotN <- n
	}()

	const budget = 600 * time.Millisecond
	start := time.Now()
	out := Check(context.Background(), Options{
		Target:  mustTarget(t, pc.LocalAddr()),
		Timeout: budget,
		Network: "udp4",
		Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
			dl, ok := ctx.Deadline()
			if !ok {
				return nil, errors.New("missing deadline")
			}
			wait := time.Until(dl) - 200*time.Millisecond
			if wait > 0 {
				timer := time.NewTimer(wait)
				select {
				case <-ctx.Done():
					timer.Stop()
					return nil, ctx.Err()
				case <-timer.C:
				}
			}
			var d net.Dialer
			return d.DialContext(ctx, network, address)
		},
	})
	elapsed := time.Since(start)

	if out.ExitCode != 1 || out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "timeout" {
		t.Fatalf("共享超时预算应判 timeout/1，得到 exit=%d report=%+v", out.ExitCode, out.Report)
	}
	if elapsed > budget+350*time.Millisecond {
		t.Fatalf("总耗时 %s 超过单次预算 %s，读阶段被单独放宽", elapsed, budget)
	}
	if elapsed < 350*time.Millisecond {
		t.Fatalf("过早返回 %s，未覆盖 dial 占用后的剩余时间", elapsed)
	}

	select {
	case n := <-gotN:
		if n != 0 {
			t.Fatalf("载荷 %d 字节，期望 0", n)
		}
	case <-time.After(time.Second):
		t.Fatal("write 未发生在同一超时预算内")
	}
}

func TestUDPZeroByteReplyIsSuccess(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()

	type obs struct {
		n    int
		werr error
	}
	got := make(chan obs, 1)
	go func() {
		buf := make([]byte, 64)
		_ = pc.SetReadDeadline(time.Now().Add(2 * time.Second))
		n, from, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			got <- obs{n: -1, werr: rerr}
			return
		}
		_, werr := pc.WriteTo(nil, from)
		got <- obs{n: n, werr: werr}
	}()

	out := Check(context.Background(), Options{
		Target:  mustTarget(t, pc.LocalAddr()),
		Timeout: 2 * time.Second,
		Network: "udp4",
	})
	o := <-got
	if o.werr != nil {
		t.Fatalf("夹具写 0 字节应答失败：%v", o.werr)
	}
	if o.n != 0 {
		t.Fatalf("探测载荷=%d，期望 0", o.n)
	}
	if out.ExitCode != 0 || out.Err != nil {
		t.Fatalf("0 字节应答应成功，exit=%d err=%+v", out.ExitCode, out.Err)
	}
	if out.Report == nil || !out.Report.Reachable || out.Report.LastMessage != "replied" {
		t.Fatalf("report=%+v", out.Report)
	}
}

func TestTCPCloseWithoutPayload(t *testing.T) {
	ln, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()

	type obs struct {
		n   int
		err error
	}
	got := make(chan obs, 1)
	go func() {
		c, aerr := ln.Accept()
		if aerr != nil {
			got <- obs{n: -1, err: aerr}
			return
		}
		defer c.Close()
		_ = c.SetReadDeadline(time.Now().Add(time.Second))
		buf := make([]byte, 32)
		n, rerr := c.Read(buf)
		got <- obs{n: n, err: rerr}
	}()

	out := Check(context.Background(), Options{
		Target:  mustTarget(t, ln.Addr()),
		Timeout: 2 * time.Second,
		Network: "tcp4",
	})
	if out.ExitCode != 0 || out.Err != nil || out.Report == nil || !out.Report.Reachable || out.Report.LastMessage != "connected" {
		t.Fatalf("TCP 握手应成功：%+v", out)
	}

	select {
	case o := <-got:
		if o.n != 0 {
			t.Fatalf("握手后发出了 %d 字节应用数据", o.n)
		}
		if o.err != nil && !errors.Is(o.err, io.EOF) {
			t.Fatalf("对端应看到关闭（EOF），得到 %v", o.err)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("监听端未观察到连接关闭")
	}
}

func TestRefusedIsUnreachableNotMissing(t *testing.T) {
	tg, perr := ParseHostPort("127.0.0.1:1")
	if perr != nil {
		t.Fatal(perr)
	}
	out := Check(context.Background(), Options{Target: tg, Timeout: 2 * time.Second, Network: "tcp4"})
	if out.ExitCode != 1 {
		t.Fatalf("拒绝连接退出码=%d，期望 1", out.ExitCode)
	}
	if out.ExitCode == 4 || out.ExitCode == 124 {
		t.Fatalf("拒绝连接不得是 %d", out.ExitCode)
	}
	if out.Err == nil || out.Err.Code != "unreachable" {
		t.Fatalf("error=%+v", out.Err)
	}
	if out.Report == nil || out.Report.Reachable {
		t.Fatal("拒绝连接不得 reachable")
	}
	want := "connection refused"
	if runtime.GOOS == "windows" {
		want = "No connection could be made because the target machine actively refused it."
	}
	if out.Report.LastMessage != want {
		t.Fatalf("last_message=%q，期望 %q", out.Report.LastMessage, want)
	}
}

func TestResolveFailureIsUnreachable(t *testing.T) {
	out := Check(context.Background(), Options{
		Target:  Target{Host: "no-such-host.invalid", Port: 1},
		Timeout: 2 * time.Second,
		Network: "tcp4",
		Dial: func(context.Context, string, string) (net.Conn, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		},
	})
	if out.ExitCode != 1 {
		t.Fatalf("解析失败退出码=%d，期望 1", out.ExitCode)
	}
	if out.ExitCode == 3 || out.ExitCode == 4 {
		t.Fatalf("解析失败不得是输入无效或资源不存在：%d", out.ExitCode)
	}
	if out.Err == nil || out.Err.Code != "unreachable" {
		t.Fatalf("error=%+v", out.Err)
	}
	if out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "no such host" {
		t.Fatalf("report=%+v", out.Report)
	}
}

func TestFamilyMismatchIsUnreachable(t *testing.T) {
	cases := []struct {
		name    string
		network string
		target  string
	}{
		{"tcp4-to-ipv6", "tcp4", "[::1]:1"},
		{"tcp6-to-ipv4", "tcp6", "127.0.0.1:1"},
		{"udp4-to-ipv6", "udp4", "[::1]:1"},
		{"udp6-to-ipv4", "udp6", "127.0.0.1:1"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			tg, perr := ParseHostPort(c.target)
			if perr != nil {
				t.Fatal(perr)
			}
			out := Check(context.Background(), Options{
				Target:  tg,
				Timeout: time.Second,
				Network: c.network,
			})
			if out.ExitCode != 1 {
				t.Fatalf("族不匹配退出码=%d，期望 1", out.ExitCode)
			}
			if out.ExitCode == 3 {
				t.Fatal("字面量与地址族不匹配不是输入无效")
			}
			if out.Err == nil || out.Err.Code != "unreachable" || out.Report == nil || out.Report.Reachable {
				t.Fatalf("outcome=%+v", out)
			}
			if out.Report.LastMessage != "no suitable address found" {
				t.Fatalf("last_message=%q", out.Report.LastMessage)
			}
		})
	}
}

func TestIPv6LoopbackWhenAvailable(t *testing.T) {
	ln, err := net.Listen("tcp6", "[::1]:0")
	if err != nil {
		t.Skip("本机无法在 ::1 监听 TCP：" + err.Error())
	}
	defer ln.Close()
	out := Check(context.Background(), Options{
		Target:  mustTarget(t, ln.Addr()),
		Timeout: 2 * time.Second,
		Network: "tcp6",
	})
	if out.ExitCode != 0 || out.Report == nil || !out.Report.Reachable || out.Report.LastMessage != "connected" {
		t.Fatalf("IPv6 TCP 应通：%+v", out)
	}

	pc, err := net.ListenPacket("udp6", "[::1]:0")
	if err != nil {
		t.Skip("本机无法在 ::1 监听 UDP：" + err.Error())
	}
	defer pc.Close()
	go func() {
		buf := make([]byte, 64)
		_ = pc.SetReadDeadline(time.Now().Add(2 * time.Second))
		n, from, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			return
		}
		_, _ = pc.WriteTo(buf[:n], from)
	}()
	udpOut := Check(context.Background(), Options{
		Target:  mustTarget(t, pc.LocalAddr()),
		Timeout: 2 * time.Second,
		Network: "udp6",
	})
	if udpOut.ExitCode != 0 || udpOut.Report == nil || !udpOut.Report.Reachable || udpOut.Report.LastMessage != "replied" {
		t.Fatalf("IPv6 UDP 应通：%+v", udpOut)
	}
}
