package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"strings"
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
	// Network 是 net.Dialer 的 network：tcp / tcp4 / tcp6 / udp / udp4 / udp6。空则 tcp（DualStack，与 v0.1/v0.2 兼容）。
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

func isUDP(network string) bool {
	return strings.HasPrefix(network, "udp")
}

func stampElapsed(report *CheckReport, start time.Time, now func() time.Time) {
	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)
}

func unreachable(report *CheckReport, msg string) Outcome {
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

func interrupted(report *CheckReport) Outcome {
	report.LastMessage = "interrupted"
	return Outcome{Report: report, ExitCode: ExitInterrupted}
}

func classifyNetErr(err error) OutcomeKind {
	if errors.Is(err, context.Canceled) && !errors.Is(err, context.DeadlineExceeded) {
		return OutcomeKindInterrupted
	}
	return OutcomeKindUnreachable
}

type OutcomeKind int

const (
	OutcomeKindUnreachable OutcomeKind = iota
	OutcomeKindInterrupted
)

func failNet(report *CheckReport, err error) Outcome {
	if classifyNetErr(err) == OutcomeKindInterrupted {
		return interrupted(report)
	}
	return unreachable(report, shortenNetErr(err))
}

// Check 执行一次性 TCP 或 UDP 探测（设计文档 §2.3 / §2.2.2）。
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
	if err != nil {
		stampElapsed(report, start, now)
		return failNet(report, err)
	}

	if isUDP(network) {
		out := probeUDP(dialCtx, conn, report)
		stampElapsed(report, start, now)
		return out
	}

	_ = conn.Close()
	stampElapsed(report, start, now)
	report.Reachable = true
	report.LastMessage = "connected"
	return Outcome{Report: report, ExitCode: ExitOK}
}

func probeUDP(ctx context.Context, conn net.Conn, report *CheckReport) Outcome {
	defer conn.Close()
	if dl, ok := ctx.Deadline(); ok {
		_ = conn.SetDeadline(dl)
	}

	if _, err := conn.Write(UDPPayload); err != nil {
		return failNet(report, err)
	}

	buf := make([]byte, 512)
	n, err := conn.Read(buf)
	if err != nil {
		return failNet(report, err)
	}
	_ = n // 应答内容不是 banner，丢弃
	report.Reachable = true
	report.LastMessage = "replied"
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
	needles := []string{
		"connection refused",
		"port unreachable",
		"forcibly closed",
		"connection reset",
		"no such host",
		"network is unreachable",
		"i/o timeout",
		"timeout",
	}
	for _, needle := range needles {
		if containsFold(s, needle) {
			if needle == "i/o timeout" || needle == "timeout" {
				return "timeout"
			}
			if needle == "forcibly closed" || needle == "connection reset" || needle == "port unreachable" {
				return "port unreachable"
			}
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
