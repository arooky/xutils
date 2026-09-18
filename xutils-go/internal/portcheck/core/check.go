package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"time"
)

// DialFunc 可注入的拨号；nil 时使用 net.Dialer。网络是 I/O，测试必须注入或夹具化。
type DialFunc func(ctx context.Context, network, address string) (net.Conn, error)

// Options 是一次检查的输入。
type Options struct {
	Target  Target
	Timeout time.Duration
	Now     func() time.Time
	Dial    DialFunc
	// Network 是 net.Dialer 的 network：tcp / tcp4 / tcp6。空则 tcp（DualStack，与 v0.1 兼容）。
	Network string
}

// Outcome 是一次检查的结果。
type Outcome struct {
	Report   *CheckReport
	Err      *Error
	ExitCode int
}

func defaultDial(ctx context.Context, network, address string) (net.Conn, error) {
	var d net.Dialer
	return d.DialContext(ctx, network, address)
}

// Check 执行一次性 TCP 探测（设计文档 §2.3）。
func Check(ctx context.Context, opts Options) Outcome {
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	dial := opts.Dial
	if dial == nil {
		dial = defaultDial
	}
	timeout := opts.Timeout
	if timeout <= 0 {
		timeout = DefaultTimeout
	}

	start := now()
	report := &CheckReport{
		Host:      opts.Target.Host,
		Port:      opts.Target.Port,
		Target:    opts.Target.Address(),
		TimeoutMs: DurationMs(timeout),
	}

	dialCtx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()

	network := opts.Network
	if network == "" {
		network = "tcp"
	}
	conn, err := dial(dialCtx, network, report.Target)
	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)

	if err != nil {
		if errors.Is(err, context.Canceled) && !errors.Is(err, context.DeadlineExceeded) {
			report.LastMessage = "interrupted"
			return Outcome{Report: report, ExitCode: ExitInterrupted}
		}
		msg := shortenNetErr(err)
		report.Reachable = false
		report.LastMessage = msg
		return Outcome{
			Report: report,
			Err: &Error{
				Code:    CodeUnreachable,
				Message: fmt.Sprintf("%s closed (%s)", report.Target, msg),
			},
			ExitCode: ExitUnreachable,
		}
	}
	_ = conn.Close()
	report.Reachable = true
	report.LastMessage = "connected"
	return Outcome{Report: report, ExitCode: ExitOK}
}

func shortenNetErr(err error) string {
	s := err.Error()
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, os.ErrDeadlineExceeded) {
		return "timeout"
	}
	if ne, ok := err.(net.Error); ok && ne.Timeout() {
		return "timeout"
	}
	for _, needle := range []string{"connection refused", "no such host", "network is unreachable", "i/o timeout", "timeout"} {
		if containsFold(s, needle) {
			return needle
		}
	}
	if i := lastSep(s, ": "); i >= 0 && i+2 < len(s) {
		return s[i+2:]
	}
	return s
}

func containsFold(s, sub string) bool {
	return bytes.Contains(bytes.ToLower([]byte(s)), []byte(sub))
}

func lastSep(s, sep string) int {
	return bytes.LastIndex([]byte(s), []byte(sep))
}
