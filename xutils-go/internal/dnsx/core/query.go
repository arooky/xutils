package core

import (
	"context"
	"errors"
	"fmt"
	"net"
	"sort"
	"strings"
	"time"

	"github.com/miekg/dns"
)

// ExchangeFunc 可注入的 --server 一次查询。DNS 是 I/O，测试可注入或自建桩。
type ExchangeFunc func(ctx context.Context, server, name string, qtype uint16) ([]dns.RR, error)

const maxCNAMEHops = 16

func lookupViaServer(ctx context.Context, opts Options, types []string) ([]Record, []string, error) {
	ex := opts.Exchange
	if ex == nil {
		ex = defaultExchange
	}
	withTTL := opts.ShowTTL

	if len(types) == 1 {
		switch types[0] {
		case "MX":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeMX)
			if err != nil {
				return nil, nil, err
			}
			return mxRecordsFromRR(rrs, withTTL), nil, nil
		case "TXT":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeTXT)
			if err != nil {
				return nil, nil, err
			}
			return txtRecordsFromRR(rrs, withTTL), nil, nil
		case "NS":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeNS)
			if err != nil {
				return nil, nil, err
			}
			return nsRecordsFromRR(rrs, withTTL), nil, nil
		case "CNAME":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeCNAME)
			if err != nil {
				return nil, nil, err
			}
			return cnameRecordsFromRR(rrs, withTTL), nil, nil
		case "PTR":
			rrs, err := ex(ctx, opts.Server, PtrQueryName(opts.Name), dns.TypePTR)
			if err != nil {
				return nil, nil, err
			}
			return ptrRecordsFromRR(rrs, withTTL), nil, nil
		case "SOA":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeSOA)
			if err != nil {
				return nil, nil, err
			}
			return soaRecordsFromRR(rrs, withTTL), nil, nil
		}
	}

	wantA, wantAAAA := false, false
	for _, t := range types {
		if t == "A" {
			wantA = true
		}
		if t == "AAAA" {
			wantAAAA = true
		}
	}

	extract := opts.ShowCNAME
	var chain []string
	var items []addrRR
	if wantA {
		rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeA)
		if err != nil {
			return nil, nil, err
		}
		items = append(items, aFromRR(rrs)...)
		if extract {
			chain = mergeCNAMEChain(chain, cnameChainFromAnswer(rrs))
		}
	}
	if wantAAAA {
		rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeAAAA)
		if err != nil {
			if len(items) == 0 || !isNotFound(err) {
				return nil, nil, err
			}
		} else {
			items = append(items, aaaaFromRR(rrs)...)
			if extract {
				chain = mergeCNAMEChain(chain, cnameChainFromAnswer(rrs))
			}
		}
	}
	return classifyAddr(items, types, withTTL), chain, nil
}

// cnameChainFromAnswer 按 Answer 出现顺序抽出 CNAME 目标。目标重复即停（环路）；最多 16 跳。
func cnameChainFromAnswer(rrs []dns.RR) []string {
	var chain []string
	seen := map[string]struct{}{}
	for _, rr := range rrs {
		c, ok := rr.(*dns.CNAME)
		if !ok || c.Target == "" {
			continue
		}
		key := strings.ToLower(dns.Fqdn(c.Target))
		if _, ok := seen[key]; ok {
			break
		}
		seen[key] = struct{}{}
		chain = append(chain, c.Target)
		if len(chain) >= maxCNAMEHops {
			break
		}
	}
	return chain
}

// mergeCNAMEChain 按首次出现顺序合并两份链（默认 A 然后 AAAA）。
func mergeCNAMEChain(dst, src []string) []string {
	if len(src) == 0 {
		return dst
	}
	seen := map[string]struct{}{}
	for _, s := range dst {
		seen[strings.ToLower(dns.Fqdn(s))] = struct{}{}
	}
	for _, s := range src {
		if s == "" {
			continue
		}
		key := strings.ToLower(dns.Fqdn(s))
		if _, ok := seen[key]; ok {
			continue
		}
		seen[key] = struct{}{}
		dst = append(dst, s)
		if len(dst) >= maxCNAMEHops {
			break
		}
	}
	return dst
}

func isNotFound(err error) bool {
	var dnsErr *net.DNSError
	return errors.As(err, &dnsErr) && dnsErr.IsNotFound
}

func defaultExchange(ctx context.Context, server, name string, qtype uint16) ([]dns.RR, error) {
	msg := new(dns.Msg)
	msg.SetQuestion(dns.Fqdn(name), qtype)
	msg.RecursionDesired = true

	r, err := exchangeOnce(ctx, "udp", msg, server)
	if err != nil {
		return nil, wrapExchangeErr(err, name, server)
	}
	if r != nil && r.Truncated {
		r, err = exchangeOnce(ctx, "tcp", msg, server)
		if err != nil {
			return nil, wrapExchangeErr(err, name, server)
		}
	}
	if r == nil {
		return nil, &net.DNSError{Err: "empty response", Name: name, Server: server}
	}
	// UDP 截断时已回退一次。RFC 2181 §9 要求忽略截断应答，不能采信其中的记录或响应码。
	if r.Truncated {
		return nil, errors.New("dns: TCP 应答仍被截断")
	}
	return answersOrRcode(r, name, server)
}

func exchangeOnce(ctx context.Context, network string, msg *dns.Msg, server string) (*dns.Msg, error) {
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	client := &dns.Client{Net: network}
	// miekg 在 Timeout==0 时读写上限是 2s，且只把 context 当作更短的截止。
	// 这里把本次剩余墙钟写进 Timeout，比较 / repeat 才不会每轮重新拿到库默认预算。
	if deadline, ok := ctx.Deadline(); ok {
		remain := time.Until(deadline)
		if remain <= 0 {
			if err := ctx.Err(); err != nil {
				return nil, err
			}
			return nil, context.DeadlineExceeded
		}
		client.Timeout = remain
	}
	// 每次交换自建连接。取消时只关闭这一条，让阻塞中的 UDP/TCP 读立刻返回；
	// miekg 的 ExchangeContext 只在开始时写下读截止，不会因 ctx 取消打断已在进行的读。
	conn, err := client.DialContext(ctx, server)
	if err != nil {
		if cerr := ctx.Err(); cerr != nil {
			return nil, cerr
		}
		return nil, err
	}
	defer conn.Close()

	stopWatch := make(chan struct{})
	defer close(stopWatch)
	go func() {
		select {
		case <-ctx.Done():
			_ = conn.Close()
		case <-stopWatch:
		}
	}()

	r, _, err := client.ExchangeWithConnContext(ctx, msg, conn)
	if err != nil {
		if cerr := ctx.Err(); cerr != nil {
			return nil, cerr
		}
		return nil, err
	}
	return r, nil
}

func wrapExchangeErr(err error, name, server string) error {
	if err == nil {
		return nil
	}
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, context.Canceled) {
		return err
	}
	timeout := false
	var ne net.Error
	if errors.As(err, &ne) && ne.Timeout() {
		timeout = true
	}
	if strings.Contains(strings.ToLower(err.Error()), "timeout") {
		timeout = true
	}
	return &net.DNSError{
		Err:         err.Error(),
		Name:        name,
		Server:      server,
		IsTimeout:   timeout,
		IsTemporary: timeout,
	}
}

func answersOrRcode(r *dns.Msg, name, server string) ([]dns.RR, error) {
	switch r.Rcode {
	case dns.RcodeSuccess:
		return r.Answer, nil
	case dns.RcodeNameError:
		return nil, &net.DNSError{Err: "no such host", Name: name, Server: server, IsNotFound: true}
	case dns.RcodeServerFailure:
		return nil, fmt.Errorf("dns: server misbehaving")
	default:
		code := dns.RcodeToString[r.Rcode]
		if code == "" {
			code = fmt.Sprintf("rcode %d", r.Rcode)
		}
		return nil, fmt.Errorf("dns: %s", strings.ToLower(code))
	}
}

type addrRR struct {
	IP  net.IP
	TTL uint32
}

func optionalTTL(ttl uint32, on bool) *uint32 {
	if !on {
		return nil
	}
	t := ttl
	return &t
}

func aFromRR(rrs []dns.RR) []addrRR {
	var ips []addrRR
	for _, rr := range rrs {
		if a, ok := rr.(*dns.A); ok && a.A != nil {
			ips = append(ips, addrRR{IP: a.A, TTL: a.Hdr.Ttl})
		}
	}
	return ips
}

func aaaaFromRR(rrs []dns.RR) []addrRR {
	var ips []addrRR
	for _, rr := range rrs {
		if aaaa, ok := rr.(*dns.AAAA); ok && aaaa.AAAA != nil {
			ips = append(ips, addrRR{IP: aaaa.AAAA, TTL: aaaa.Hdr.Ttl})
		}
	}
	return ips
}

func mxRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	type item struct {
		pref uint16
		host string
		val  string
		ttl  uint32
	}
	var items []item
	seen := make(map[string]struct{})
	for _, rr := range rrs {
		mx, ok := rr.(*dns.MX)
		if !ok {
			continue
		}
		host := strings.TrimSpace(mx.Mx)
		if host == "" {
			continue
		}
		val := fmt.Sprintf("%d %s", mx.Preference, host)
		if _, ok := seen[val]; ok {
			continue
		}
		seen[val] = struct{}{}
		items = append(items, item{pref: mx.Preference, host: host, val: val, ttl: mx.Hdr.Ttl})
	}
	sort.Slice(items, func(i, j int) bool {
		if items[i].pref != items[j].pref {
			return items[i].pref < items[j].pref
		}
		return items[i].host < items[j].host
	})
	recs := make([]Record, 0, len(items))
	for _, it := range items {
		recs = append(recs, Record{Type: "MX", Value: it.val, TTL: optionalTTL(it.ttl, withTTL)})
	}
	return recs
}

func txtRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, rr := range rrs {
		txt, ok := rr.(*dns.TXT)
		if !ok {
			continue
		}
		s := strings.Join(txt.Txt, "")
		if _, ok := seen[s]; ok {
			continue
		}
		seen[s] = struct{}{}
		recs = append(recs, Record{Type: "TXT", Value: s, TTL: optionalTTL(txt.Hdr.Ttl, withTTL)})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func nsRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, rr := range rrs {
		ns, ok := rr.(*dns.NS)
		if !ok {
			continue
		}
		host := strings.TrimSpace(ns.Ns)
		if host == "" {
			continue
		}
		if _, ok := seen[host]; ok {
			continue
		}
		seen[host] = struct{}{}
		recs = append(recs, Record{Type: "NS", Value: host, TTL: optionalTTL(ns.Hdr.Ttl, withTTL)})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}

func cnameRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, rr := range rrs {
		c, ok := rr.(*dns.CNAME)
		if !ok || c.Target == "" {
			continue
		}
		key := strings.ToLower(c.Target)
		if _, ok := seen[key]; ok {
			continue
		}
		seen[key] = struct{}{}
		recs = append(recs, Record{Type: "CNAME", Value: c.Target, TTL: optionalTTL(c.Hdr.Ttl, withTTL)})
	}
	return recs
}

func ptrRecordsFromRR(rrs []dns.RR, withTTL bool) []Record {
	var recs []Record
	seen := make(map[string]struct{})
	for _, rr := range rrs {
		p, ok := rr.(*dns.PTR)
		if !ok {
			continue
		}
		host := strings.TrimSpace(p.Ptr)
		if host == "" {
			continue
		}
		if _, ok := seen[host]; ok {
			continue
		}
		seen[host] = struct{}{}
		recs = append(recs, Record{Type: "PTR", Value: host, TTL: optionalTTL(p.Hdr.Ttl, withTTL)})
	}
	sort.Slice(recs, func(i, j int) bool {
		return recs[i].Value < recs[j].Value
	})
	return recs
}
