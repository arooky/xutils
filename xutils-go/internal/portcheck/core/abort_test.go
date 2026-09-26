package core

import (
	"context"
	"errors"
	"net"
	"os"
	"sync"
	"testing"
	"time"
)

// gateConn 用 channel 固定 Read 的解锁原因，避免用 sleep 撞竞态。
// release 与 closed 二选一：测试只打开其中一条，select 不会随机命中。
type gateConn struct {
	entered chan struct{}
	release chan error
	closed  chan struct{}
	onClose error

	once sync.Once
	mu   sync.Mutex
	nWr  int
}

func newGateConn(onClose error) *gateConn {
	return &gateConn{
		entered: make(chan struct{}),
		release: make(chan error, 1),
		closed:  make(chan struct{}),
		onClose: onClose,
	}
}

func (c *gateConn) Read([]byte) (int, error) {
	c.once.Do(func() { close(c.entered) })
	select {
	case err := <-c.release:
		if err == nil {
			return 0, nil
		}
		return 0, err
	case <-c.closed:
		return 0, c.onClose
	}
}

func (c *gateConn) Write(b []byte) (int, error) {
	c.mu.Lock()
	c.nWr = len(b)
	c.mu.Unlock()
	return len(b), nil
}

func (c *gateConn) Close() error {
	c.mu.Lock()
	select {
	case <-c.closed:
	default:
		close(c.closed)
	}
	c.mu.Unlock()
	return nil
}

func (c *gateConn) LocalAddr() net.Addr              { return stubAddr("127.0.0.1:9") }
func (c *gateConn) RemoteAddr() net.Addr             { return stubAddr("127.0.0.1:1") }
func (c *gateConn) SetDeadline(time.Time) error      { return nil }
func (c *gateConn) SetReadDeadline(time.Time) error  { return nil }
func (c *gateConn) SetWriteDeadline(time.Time) error { return nil }

func (c *gateConn) written() int {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.nWr
}

type timeoutNetErr struct{}

func (timeoutNetErr) Error() string   { return "i/o timeout" }
func (timeoutNetErr) Timeout() bool   { return true }
func (timeoutNetErr) Temporary() bool { return true }

func udpCheck(ctx context.Context, timeout time.Duration, conn *gateConn) Outcome {
	return Check(ctx, Options{
		Target:  Target{Host: "127.0.0.1", Port: 9},
		Timeout: timeout,
		Network: "udp4",
		Dial: func(context.Context, string, string) (net.Conn, error) {
			return conn, nil
		},
	})
}

func TestUDPAbortKeepsRefusedApartFromClose(t *testing.T) {
	const refused = "read udp 127.0.0.1:9->127.0.0.1:1: connection refused"

	t.Run("close-from-cancel", func(t *testing.T) {
		conn := newGateConn(net.ErrClosed)
		ctx, cancel := context.WithCancel(context.Background())
		done := make(chan Outcome, 1)
		go func() {
			done <- udpCheck(ctx, 5*time.Second, conn)
		}()
		<-conn.entered
		cancel()
		out := <-done
		if out.ExitCode != 130 || out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "interrupted" {
			t.Fatalf("主动关闭应是取消：exit=%d report=%+v", out.ExitCode, out.Report)
		}
		if conn.written() != 0 {
			t.Fatalf("载荷=%d，期望 0", conn.written())
		}
	})

	t.Run("close-from-deadline", func(t *testing.T) {
		conn := newGateConn(net.ErrClosed)
		parent, stop := context.WithDeadline(context.Background(), time.Now().Add(-time.Second))
		defer stop()
		out := udpCheck(parent, time.Hour, conn)
		if out.ExitCode != 1 || out.ExitCode == 124 {
			t.Fatalf("截止关闭应是 1，得到 %d", out.ExitCode)
		}
		if out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "timeout" {
			t.Fatalf("report=%+v", out.Report)
		}
	})

	t.Run("refused-without-cancel", func(t *testing.T) {
		conn := newGateConn(net.ErrClosed)
		done := make(chan Outcome, 1)
		go func() {
			done <- udpCheck(context.Background(), 5*time.Second, conn)
		}()
		<-conn.entered
		conn.release <- errors.New(refused)
		out := <-done
		if out.ExitCode != 1 || out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "connection refused" {
			t.Fatalf("明确拒绝：exit=%d report=%+v", out.ExitCode, out.Report)
		}
	})

	t.Run("refused-after-cancel-close", func(t *testing.T) {
		conn := newGateConn(errors.New(refused))
		ctx, cancel := context.WithCancel(context.Background())
		done := make(chan Outcome, 1)
		go func() {
			done <- udpCheck(ctx, 5*time.Second, conn)
		}()
		<-conn.entered
		cancel()
		out := <-done
		if out.ExitCode != 1 || out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "connection refused" {
			t.Fatalf("拒绝与取消交错仍应是 connection refused/1，得到 exit=%d report=%+v", out.ExitCode, out.Report)
		}
		if out.ExitCode == 130 || out.Report.LastMessage == "interrupted" || out.Report.LastMessage == "timeout" {
			t.Fatal("明确拒绝被改写成取消或超时")
		}
	})

	t.Run("refused-after-deadline-close", func(t *testing.T) {
		conn := newGateConn(errors.New(refused))
		parent, stop := context.WithDeadline(context.Background(), time.Now().Add(-time.Second))
		defer stop()
		out := udpCheck(parent, time.Hour, conn)
		if out.ExitCode != 1 || out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "connection refused" {
			t.Fatalf("拒绝与截止交错仍应是 connection refused/1，得到 exit=%d report=%+v", out.ExitCode, out.Report)
		}
		if out.Report.LastMessage == "timeout" {
			t.Fatal("明确拒绝被改写成 timeout")
		}
	})

	t.Run("timeout-without-cancel", func(t *testing.T) {
		conn := newGateConn(net.ErrClosed)
		done := make(chan Outcome, 1)
		go func() {
			done <- udpCheck(context.Background(), 5*time.Second, conn)
		}()
		<-conn.entered
		conn.release <- os.ErrDeadlineExceeded
		out := <-done
		if out.ExitCode != 1 || out.ExitCode == 124 {
			t.Fatalf("网络超时应是 1，得到 %d", out.ExitCode)
		}
		if out.Report == nil || out.Report.Reachable || out.Report.LastMessage != "timeout" {
			t.Fatalf("report=%+v", out.Report)
		}
	})

	t.Run("deadline-error-after-cancel-close", func(t *testing.T) {
		conn := newGateConn(timeoutNetErr{})
		ctx, cancel := context.WithCancel(context.Background())
		done := make(chan Outcome, 1)
		go func() {
			done <- udpCheck(ctx, 5*time.Second, conn)
		}()
		<-conn.entered
		cancel()
		out := <-done
		if out.ExitCode != 130 || out.Report == nil || out.Report.LastMessage != "interrupted" {
			t.Fatalf("取消触发的超时形态错误仍应是 interrupted/130，得到 exit=%d report=%+v", out.ExitCode, out.Report)
		}
	})
}
