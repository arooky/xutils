package core

import (
	"context"
	"errors"
	"io"
	"net"
	"testing"
	"time"
)

type stubAddr string

func (s stubAddr) Network() string { return "tcp" }
func (s stubAddr) String() string  { return string(s) }

type stubConn struct{}

func (stubConn) Read([]byte) (int, error)         { return 0, io.EOF }
func (stubConn) Write([]byte) (int, error)        { return 0, nil }
func (stubConn) Close() error                     { return nil }
func (stubConn) LocalAddr() net.Addr              { return stubAddr("127.0.0.1:9") }
func (stubConn) RemoteAddr() net.Addr             { return stubAddr("127.0.0.1:1") }
func (stubConn) SetDeadline(time.Time) error      { return nil }
func (stubConn) SetReadDeadline(time.Time) error  { return nil }
func (stubConn) SetWriteDeadline(time.Time) error { return nil }

func TestCheckInjectedDialOpen(t *testing.T) {
	t.Parallel()
	fixed := time.Date(2026, 9, 16, 12, 0, 0, 0, time.UTC)
	n := 0
	now := func() time.Time {
		n++
		return fixed.Add(time.Duration(n) * time.Millisecond)
	}
	out := Check(context.Background(), Options{
		Target:  Target{Host: "127.0.0.1", Port: 80},
		Timeout: time.Second,
		Now:     now,
		Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
			if network != "tcp" || address != "127.0.0.1:80" {
				t.Fatalf("dial %s %s", network, address)
			}
			return stubConn{}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || !out.Report.Reachable {
		t.Fatalf("应通：%+v", out)
	}
	if out.Report.LastMessage != "connected" || out.Report.ElapsedMs <= 0 {
		t.Fatalf("report=%+v", out.Report)
	}
}

func TestCheckInjectedDialNetwork(t *testing.T) {
	t.Parallel()
	for _, network := range []string{"tcp4", "tcp6"} {
		n := network
		t.Run(n, func(t *testing.T) {
			t.Parallel()
			out := Check(context.Background(), Options{
				Target:  Target{Host: "127.0.0.1", Port: 80},
				Timeout: time.Second,
				Network: n,
				Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
					if network != n || address != "127.0.0.1:80" {
						t.Fatalf("dial %s %s", network, address)
					}
					return stubConn{}, nil
				},
			})
			if out.ExitCode != ExitOK || out.Report == nil || !out.Report.Reachable {
				t.Fatalf("应通：%+v", out)
			}
		})
	}
}

func TestCheckInjectedDialRefused(t *testing.T) {
	t.Parallel()
	out := Check(context.Background(), Options{
		Target:  Target{Host: "127.0.0.1", Port: 1},
		Timeout: time.Second,
		Dial: func(context.Context, string, string) (net.Conn, error) {
			return nil, errors.New("dial tcp 127.0.0.1:1: connect: connection refused")
		},
	})
	if out.ExitCode != ExitUnreachable || out.Err == nil || out.Err.Code != CodeUnreachable {
		t.Fatalf("应不通：%+v", out)
	}
	if out.Report.Reachable || out.Report.LastMessage != "connection refused" {
		t.Fatalf("report=%+v", out.Report)
	}
}

func TestCheckInjectedDialTimeout(t *testing.T) {
	t.Parallel()
	out := Check(context.Background(), Options{
		Target:  Target{Host: "192.0.2.1", Port: 80},
		Timeout: 50 * time.Millisecond,
		Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
			<-ctx.Done()
			return nil, ctx.Err()
		},
	})
	if out.ExitCode != ExitUnreachable {
		t.Fatalf("拨号超时应 1，得到 %d", out.ExitCode)
	}
	if out.Report.LastMessage != "timeout" {
		t.Fatalf("message=%q", out.Report.LastMessage)
	}
}

func TestCheckLocalListenAndClosed(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()

	host, port, err := net.SplitHostPort(ln.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	tg, perr := ParseHostAndPort(host, port)
	if perr != nil {
		t.Fatal(perr)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	out := Check(ctx, Options{Target: tg, Timeout: 2 * time.Second})
	if out.ExitCode != ExitOK || !out.Report.Reachable {
		t.Fatalf("应连上本地监听：%+v", out)
	}

	closed, perr := ParseHostPort("127.0.0.1:1")
	if perr != nil {
		t.Fatal(perr)
	}
	out = Check(ctx, Options{Target: closed, Timeout: 2 * time.Second})
	if out.ExitCode != ExitUnreachable || out.Report.Reachable {
		t.Fatalf("关闭端口不应成功：%+v", out)
	}
}

func TestShortenNetErr(t *testing.T) {
	t.Parallel()
	if got := shortenNetErr(context.DeadlineExceeded); got != "timeout" {
		t.Fatalf("deadline → %q", got)
	}
	if got := shortenNetErr(errors.New("dial tcp [::1]:1: connectex: No connection could be made because the target machine actively refused it.")); got == "" {
		t.Fatal("windows refused 应保留尾段")
	}
	if got := shortenNetErr(errors.New("read udp 127.0.0.1:9->127.0.0.1:1: wsarecvfrom: An existing connection was forcibly closed by the remote host.")); got != "port unreachable" {
		t.Fatalf("windows udp reset → %q", got)
	}
	if got := shortenNetErr(errors.New("read udp 127.0.0.1:9->127.0.0.1:1: connection refused")); got != "connection refused" {
		t.Fatalf("unix udp refused → %q", got)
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
func (udpStubConn) LocalAddr() net.Addr              { return stubAddr("127.0.0.1:9") }
func (udpStubConn) RemoteAddr() net.Addr             { return stubAddr("127.0.0.1:1") }
func (udpStubConn) SetDeadline(time.Time) error      { return nil }
func (udpStubConn) SetReadDeadline(time.Time) error  { return nil }
func (udpStubConn) SetWriteDeadline(time.Time) error { return nil }

func TestCheckUDPInjectedReply(t *testing.T) {
	t.Parallel()
	out := Check(context.Background(), Options{
		Target:  Target{Host: "127.0.0.1", Port: 9},
		Timeout: time.Second,
		Network: "udp",
		Dial: func(_ context.Context, network, address string) (net.Conn, error) {
			if network != "udp" || address != "127.0.0.1:9" {
				t.Fatalf("dial %s %s", network, address)
			}
			return udpStubConn{readFn: func([]byte) (int, error) { return 0, nil }}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || !out.Report.Reachable {
		t.Fatalf("UDP 应答应通：%+v", out)
	}
	if out.Report.LastMessage != "replied" {
		t.Fatalf("last_message=%q", out.Report.LastMessage)
	}
}

func TestCheckUDPInjectedICMP(t *testing.T) {
	t.Parallel()
	out := Check(context.Background(), Options{
		Target:  Target{Host: "127.0.0.1", Port: 1},
		Timeout: time.Second,
		Network: "udp4",
		Dial: func(_ context.Context, network, address string) (net.Conn, error) {
			if network != "udp4" {
				t.Fatalf("network=%s", network)
			}
			_ = address
			return udpStubConn{
				readFn: func([]byte) (int, error) {
					return 0, errors.New("read udp 127.0.0.1:9->127.0.0.1:1: connection refused")
				},
			}, nil
		},
	})
	if out.ExitCode != ExitUnreachable || out.Report.Reachable {
		t.Fatalf("ICMP 拒绝应 1：%+v", out)
	}
	if out.Report.LastMessage != "connection refused" {
		t.Fatalf("last_message=%q", out.Report.LastMessage)
	}
}

func TestCheckUDPInjectedTimeout(t *testing.T) {
	t.Parallel()
	out := Check(context.Background(), Options{
		Target:  Target{Host: "192.0.2.1", Port: 80},
		Timeout: 50 * time.Millisecond,
		Network: "udp",
		Dial: func(ctx context.Context, network, address string) (net.Conn, error) {
			_ = network
			_ = address
			return udpStubConn{
				readFn: func([]byte) (int, error) {
					<-ctx.Done()
					return 0, ctx.Err()
				},
			}, nil
		},
	})
	if out.ExitCode != ExitUnreachable {
		t.Fatalf("UDP 超时应 1，得到 %d", out.ExitCode)
	}
	if out.Report.LastMessage != "timeout" {
		t.Fatalf("超时应 last_message=timeout，得到 %q", out.Report.LastMessage)
	}
	if out.Report.Reachable {
		t.Fatal("超时不得当作 reachable")
	}
}

func TestCheckUDPLocalEcho(t *testing.T) {
	pc, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer pc.Close()
	go func() {
		buf := make([]byte, 64)
		n, from, rerr := pc.ReadFrom(buf)
		if rerr != nil {
			return
		}
		_, _ = pc.WriteTo(buf[:n], from)
	}()

	host, port, err := net.SplitHostPort(pc.LocalAddr().String())
	if err != nil {
		t.Fatal(err)
	}
	tg, perr := ParseHostAndPort(host, port)
	if perr != nil {
		t.Fatal(perr)
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	out := Check(ctx, Options{Target: tg, Timeout: 2 * time.Second, Network: "udp4"})
	if out.ExitCode != ExitOK || !out.Report.Reachable || out.Report.LastMessage != "replied" {
		t.Fatalf("本机 UDP 应答桩应通：%+v", out)
	}

	closed, perr := ParseHostPort("127.0.0.1:1")
	if perr != nil {
		t.Fatal(perr)
	}
	out = Check(ctx, Options{Target: closed, Timeout: 300 * time.Millisecond, Network: "udp4"})
	if out.ExitCode != ExitUnreachable || out.Report.Reachable {
		t.Fatalf("关闭 UDP 端口不应成功：%+v", out)
	}
}
