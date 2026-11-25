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

// LookupFunc 可注入的 A/AAAA 查找；nil 时使用 net.DefaultResolver.LookupIP。DNS 是 I/O，测试必须注入或夹具化。
type LookupFunc func(ctx context.Context, network, host string) ([]net.IP, error)

// LookupMXFunc 可注入的 MX 查找。
type LookupMXFunc func(ctx context.Context, name string) ([]*net.MX, error)

// LookupTXTFunc 可注入的 TXT 查找。
type LookupTXTFunc func(ctx context.Context, name string) ([]string, error)

// LookupNSFunc 可注入的 NS 查找。
type LookupNSFunc func(ctx context.Context, name string) ([]*net.NS, error)

// LookupCNAMEFunc 可注入的 CNAME 查找（系统通道；返回规范名）。
type LookupCNAMEFunc func(ctx context.Context, name string) (string, error)

// LookupAddrFunc 可注入的 PTR 反向查找（系统通道；addr 为 IP 字面量）。
type LookupAddrFunc func(ctx context.Context, addr string) ([]string, error)

// LookupSOAFunc 可注入的 SOA 查找（系统通道）。Go 标准库无 LookupSOA。
type LookupSOAFunc func(ctx context.Context, name string) ([]SOAData, error)

// Lookups 把可注入的系统解析器入口收在一处；零值字段走 DefaultResolver。
type Lookups struct {
	IP       LookupFunc
	MX       LookupMXFunc
	TXT      LookupTXTFunc
	NS       LookupNSFunc
	CNAME    LookupCNAMEFunc
	Addr     LookupAddrFunc
	SOA      LookupSOAFunc
	Exchange ExchangeFunc
	// Now 可注入时钟；nil 时用 time.Now。生产路径不设置，测试用来锁死 elapsed。
	Now func() time.Time
}

// Options 是一次查找的输入。
type Options struct {
	historyContext     context.Context
	HistoryMemoryBytes int    // 任务内I/O测试可缩小历史块；不是CLI选项。
	TemporaryRoot      string // 私有存储根；空使用系统临时目录。
	Name               string
	Types              []string
	Timeout            time.Duration
	Server             string // 规范化 host:port；空则走系统解析器
	Compare            bool   // --compare-system：系统通道 vs Server 通道
	ShowCNAME          bool   // --cname：从 --server A/AAAA Answer 抽链
	Repeat             int    // --repeat：≥2 时连续查询 n 次并比较 RDATA；0 表示未开
	ShowTTL            bool   // --ttl：把 --server Answer 所求类型 RR 的 TTL 秒写入 Record.TTL
	Now                func() time.Time
	Lookup             LookupFunc
	LookupMX           LookupMXFunc
	LookupTXT          LookupTXTFunc
	LookupNS           LookupNSFunc
	LookupCNAME        LookupCNAMEFunc
	LookupAddr         LookupAddrFunc
	LookupSOA          LookupSOAFunc
	// Exchange 可注入 --server 报文通道；nil 时用 miekg/dns。
	Exchange ExchangeFunc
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

func defaultLookupMX(ctx context.Context, name string) ([]*net.MX, error) {
	return net.DefaultResolver.LookupMX(ctx, name)
}

func defaultLookupTXT(ctx context.Context, name string) ([]string, error) {
	return net.DefaultResolver.LookupTXT(ctx, name)
}

func defaultLookupNS(ctx context.Context, name string) ([]*net.NS, error) {
	return net.DefaultResolver.LookupNS(ctx, name)
}

func defaultLookupCNAME(ctx context.Context, name string) (string, error) {
	return net.DefaultResolver.LookupCNAME(ctx, name)
}

func defaultLookupAddr(ctx context.Context, addr string) ([]string, error) {
	return net.DefaultResolver.LookupAddr(ctx, addr)
}

// Lookup 执行一次 DNS 解析（设计文档 §2.3）：无 Server 走系统解析器，有 Server 发查询报文。
func Lookup(ctx context.Context, opts Options) Outcome {
	now := opts.Now
	if now == nil {
		now = time.Now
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
		Server:    opts.Server,
	}

	lookupCtx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()

	if opts.Repeat >= 2 {
		opts.historyContext = ctx
		return lookupRepeat(lookupCtx, opts, report, now, start, types)
	}
	if opts.Compare {
		return lookupCompare(lookupCtx, opts, report, now, start, types)
	}

	var recs []Record
	var chain []string
	var err error
	if opts.Server != "" {
		recs, chain, err = lookupViaServer(lookupCtx, opts, types)
	} else {
		recs, err = lookupRecords(lookupCtx, opts, types)
	}
	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)
	attachCNAME(report, opts, types, chain)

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

	report.Records = recs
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

func lookupRecords(ctx context.Context, opts Options, types []string) ([]Record, error) {
	if len(types) == 1 {
		switch types[0] {
		case "MX":
			fn := opts.LookupMX
			if fn == nil {
				fn = defaultLookupMX
			}
			mxs, err := fn(ctx, opts.Name)
			if err != nil {
				return nil, err
			}
			return classifyMX(mxs), nil
		case "TXT":
			fn := opts.LookupTXT
			if fn == nil {
				fn = defaultLookupTXT
			}
			txts, err := fn(ctx, opts.Name)
			if err != nil {
				return nil, err
			}
			return classifyTXT(txts), nil
		case "NS":
			fn := opts.LookupNS
			if fn == nil {
				fn = defaultLookupNS
			}
			nss, err := fn(ctx, opts.Name)
			if err != nil {
				return nil, err
			}
			return classifyNS(nss), nil
		case "CNAME":
			fn := opts.LookupCNAME
			if fn == nil {
				fn = defaultLookupCNAME
			}
			canon, err := fn(ctx, opts.Name)
			if err != nil {
				return nil, err
			}
			return classifySystemCNAME(opts.Name, canon), nil
		case "PTR":
			fn := opts.LookupAddr
			if fn == nil {
				fn = defaultLookupAddr
			}
			names, err := fn(ctx, PtrLookupAddr(opts.Name))
			if err != nil {
				return nil, err
			}
			return classifyPTR(names), nil
		case "SOA":
			fn := opts.LookupSOA
			if fn == nil {
				fn = defaultLookupSOA
			}
			items, err := fn(ctx, opts.Name)
			if err != nil {
				return nil, err
			}
			return classifySOA(items), nil
		}
	}
	lookup := opts.Lookup
	if lookup == nil {
		lookup = defaultLookup
	}
	ips, err := lookup(ctx, NetworkFor(types), opts.Name)
	if err != nil {
		return nil, err
	}
	return classifyRecords(ips, types), nil
}

func classifyRecords(ips []net.IP, types []string) []Record {
	items := make([]addrRR, 0, len(ips))
	for _, ip := range ips {
		items = append(items, addrRR{IP: ip})
	}
	return classifyAddr(items, types, false)
}

func classifyAddr(items []addrRR, types []string, withTTL bool) []Record {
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
	for _, it := range items {
		if it.IP == nil {
			continue
		}
		if v4 := it.IP.To4(); v4 != nil {
			if !wantA {
				continue
			}
			val := v4.String()
			key := "A|" + val
			if _, ok := seen[key]; ok {
				continue
			}
			seen[key] = struct{}{}
			recs = append(recs, Record{Type: "A", Value: val, TTL: optionalTTL(it.TTL, withTTL)})
			continue
		}
		if !wantAAAA {
			continue
		}
		v6 := it.IP.To16()
		if v6 == nil {
			continue
		}
		val := v6.String()
		key := "AAAA|" + val
		if _, ok := seen[key]; ok {
			continue
		}
		seen[key] = struct{}{}
		recs = append(recs, Record{Type: "AAAA", Value: val, TTL: optionalTTL(it.TTL, withTTL)})
	}
	sort.Slice(recs, func(i, j int) bool {
		if recs[i].Type != recs[j].Type {
			return recs[i].Type == "A"
		}
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func classifyMX(mxs []*net.MX) []Record {
	type item struct {
		pref uint16
		host string
		val  string
	}
	var items []item
	seen := make(map[string]struct{})
	for _, mx := range mxs {
		if mx == nil {
			continue
		}
		host := strings.TrimSpace(mx.Host)
		if host == "" {
			continue
		}
		val := fmt.Sprintf("%d %s", mx.Pref, host)
		if _, ok := seen[val]; ok {
			continue
		}
		seen[val] = struct{}{}
		items = append(items, item{pref: mx.Pref, host: host, val: val})
	}
	sort.Slice(items, func(i, j int) bool {
		if items[i].pref != items[j].pref {
			return items[i].pref < items[j].pref
		}
		return items[i].host < items[j].host
	})
	recs := make([]Record, 0, len(items))
	for _, it := range items {
		recs = append(recs, Record{Type: "MX", Value: it.val})
	}
	return recs
}

func classifyTXT(txts []string) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, s := range txts {
		if _, ok := seen[s]; ok {
			continue
		}
		seen[s] = struct{}{}
		recs = append(recs, Record{Type: "TXT", Value: s})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func classifyNS(nss []*net.NS) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, ns := range nss {
		if ns == nil {
			continue
		}
		host := strings.TrimSpace(ns.Host)
		if host == "" {
			continue
		}
		if _, ok := seen[host]; ok {
			continue
		}
		seen[host] = struct{}{}
		recs = append(recs, Record{Type: "NS", Value: host})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func classifyPTR(names []string) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, s := range names {
		s = strings.TrimSpace(s)
		if s == "" {
			continue
		}
		if _, ok := seen[s]; ok {
			continue
		}
		seen[s] = struct{}{}
		recs = append(recs, Record{Type: "PTR", Value: s})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func classifyCNAME(targets []string) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, t := range targets {
		t = strings.TrimSpace(t)
		if t == "" {
			continue
		}
		key := strings.ToLower(t)
		if _, ok := seen[key]; ok {
			continue
		}
		seen[key] = struct{}{}
		recs = append(recs, Record{Type: "CNAME", Value: t})
	}
	return recs
}

func classifySystemCNAME(name, canon string) []Record {
	if cnameIsSelf(name, canon) {
		return []Record{}
	}
	return []Record{{Type: "CNAME", Value: canon}}
}

func cnameIsSelf(name, canon string) bool {
	a := strings.TrimSuffix(strings.ToLower(strings.TrimSpace(name)), ".")
	b := strings.TrimSuffix(strings.ToLower(strings.TrimSpace(canon)), ".")
	return a == b || b == ""
}

func wantsAddressTypes(types []string) bool {
	for _, t := range types {
		if t == "A" || t == "AAAA" {
			return true
		}
	}
	return false
}

func attachCNAME(report *LookupReport, opts Options, types []string, chain []string) {
	if report == nil || !opts.ShowCNAME || opts.Server == "" || !wantsAddressTypes(types) {
		return
	}
	if chain == nil {
		chain = []string{}
	}
	report.CNAME = &chain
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
