package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"sort"
	"strings"
	"time"
)

// LookupFunc 可注入的查找；nil 时使用 net.DefaultResolver.LookupIP。DNS 是 I/O，测试必须注入或夹具化。
type LookupFunc func(ctx context.Context, network, host string) ([]net.IP, error)

// Options 是一次查找的输入。
type Options struct {
	Name    string
	Types   []string
	Timeout time.Duration
	Now     func() time.Time
	Lookup  LookupFunc
}

// Outcome 是一次查找的结果。
type Outcome struct {
	Report   *LookupReport
	Err      *Error
	ExitCode int
}

func defaultLookup(ctx context.Context, network, host string) ([]net.IP, error) {
	return net.DefaultResolver.LookupIP(ctx, network, host)
}

// Lookup 执行一次系统 DNS 解析（设计文档 §2.3）。
func Lookup(ctx context.Context, opts Options) Outcome {
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	lookup := opts.Lookup
	if lookup == nil {
		lookup = defaultLookup
	}
	timeout := opts.Timeout
	if timeout <= 0 {
		timeout = DefaultTimeout
	}
	types := opts.Types
	if len(types) == 0 {
		types = []string{"A", "AAAA"}
	}

	start := now()
	report := &LookupReport{
		Name:      opts.Name,
		Types:     append([]string(nil), types...),
		Records:   []Record{},
		TimeoutMs: DurationMs(timeout),
	}

	lookupCtx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()

	ips, err := lookup(lookupCtx, NetworkFor(types), opts.Name)
	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)

	if err != nil {
		code, exit, short := classifyLookupErr(err)
		if exit == ExitInterrupted {
			return Outcome{Report: report, ExitCode: ExitInterrupted}
		}
		report.Records = []Record{}
		msg := fmt.Sprintf("%s: %s", opts.Name, short)
		if code == CodeNotFound {
			msg = fmt.Sprintf("%s: NXDOMAIN", opts.Name)
		}
		if code == CodeTimeout {
			msg = fmt.Sprintf("%s: lookup timeout", opts.Name)
		}
		return Outcome{
			Report: report,
			Err: &Error{
				Code:    code,
				Message: msg,
			},
			ExitCode: exit,
		}
	}

	report.Records = classifyRecords(ips, types)
	if len(report.Records) == 0 {
		return Outcome{
			Report: report,
			Err: &Error{
				Code:    CodeNoRecords,
				Message: fmt.Sprintf("%s: no %s records", opts.Name, strings.Join(types, "/")),
			},
			ExitCode: ExitNo,
		}
	}
	return Outcome{Report: report, ExitCode: ExitOK}
}

func classifyRecords(ips []net.IP, types []string) []Record {
	wantA, wantAAAA := false, false
	for _, t := range types {
		if t == "A" {
			wantA = true
		}
		if t == "AAAA" {
			wantAAAA = true
		}
	}
	var recs []Record
	seen := make(map[string]struct{})
	for _, ip := range ips {
		if ip == nil {
			continue
		}
		if v4 := ip.To4(); v4 != nil {
			if !wantA {
				continue
			}
			val := v4.String()
			key := "A|" + val
			if _, ok := seen[key]; ok {
				continue
			}
			seen[key] = struct{}{}
			recs = append(recs, Record{Type: "A", Value: val})
			continue
		}
		if !wantAAAA {
			continue
		}
		v6 := ip.To16()
		if v6 == nil {
			continue
		}
		val := v6.String()
		key := "AAAA|" + val
		if _, ok := seen[key]; ok {
			continue
		}
		seen[key] = struct{}{}
		recs = append(recs, Record{Type: "AAAA", Value: val})
	}
	sort.Slice(recs, func(i, j int) bool {
		if recs[i].Type != recs[j].Type {
			return recs[i].Type == "A"
		}
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func classifyLookupErr(err error) (code string, exit int, short string) {
	if errors.Is(err, context.Canceled) && !errors.Is(err, context.DeadlineExceeded) {
		return "", ExitInterrupted, "interrupted"
	}
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, os.ErrDeadlineExceeded) {
		return CodeTimeout, ExitTimeout, "timeout"
	}
	var dnsErr *net.DNSError
	if errors.As(err, &dnsErr) {
		if dnsErr.IsNotFound {
			return CodeNotFound, ExitNotFound, "NXDOMAIN"
		}
		if dnsErr.IsTimeout {
			return CodeTimeout, ExitTimeout, "timeout"
		}
	}
	var ne net.Error
	if errors.As(err, &ne) && ne.Timeout() {
		return CodeTimeout, ExitTimeout, "timeout"
	}
	return CodeLookupFailed, ExitNo, shortenNetErr(err)
}

func shortenNetErr(err error) string {
	s := err.Error()
	for _, needle := range []string{"no such host", "server misbehaving", "i/o timeout", "timeout"} {
		if containsFold(s, needle) {
			return needle
		}
	}
	if i := bytes.LastIndex([]byte(s), []byte(": ")); i >= 0 && i+2 < len(s) {
		return s[i+2:]
	}
	return s
}

func containsFold(s, sub string) bool {
	return bytes.Contains(bytes.ToLower([]byte(s)), []byte(sub))
}
