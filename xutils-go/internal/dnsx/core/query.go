package core

import (
	"context"
	"errors"
	"fmt"
	"net"
	"strings"

	"github.com/miekg/dns"
)

// ExchangeFunc 可注入的 --server 一次查询。DNS 是 I/O，测试可注入或自建桩。
type ExchangeFunc func(ctx context.Context, server, name string, qtype uint16) ([]dns.RR, error)

func lookupViaServer(ctx context.Context, opts Options, types []string) ([]Record, error) {
	ex := opts.Exchange
	if ex == nil {
		ex = defaultExchange
	}

	if len(types) == 1 {
		switch types[0] {
		case "MX":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeMX)
			if err != nil {
				return nil, err
			}
			return classifyMX(mxFromRR(rrs)), nil
		case "TXT":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeTXT)
			if err != nil {
				return nil, err
			}
			return classifyTXT(txtFromRR(rrs)), nil
		case "NS":
			rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeNS)
			if err != nil {
				return nil, err
			}
			return classifyNS(nsFromRR(rrs)), nil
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

	var ips []net.IP
	if wantA {
		rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeA)
		if err != nil {
			return nil, err
		}
		ips = append(ips, aFromRR(rrs)...)
	}
	if wantAAAA {
		rrs, err := ex(ctx, opts.Server, opts.Name, dns.TypeAAAA)
		if err != nil {
			if len(ips) == 0 || !isNotFound(err) {
				return nil, err
			}
		} else {
			ips = append(ips, aaaaFromRR(rrs)...)
		}
	}
	return classifyRecords(ips, types), nil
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
	return answersOrRcode(r, name, server)
}

func exchangeOnce(ctx context.Context, network string, msg *dns.Msg, server string) (*dns.Msg, error) {
	client := &dns.Client{Net: network}
	r, _, err := client.ExchangeContext(ctx, msg, server)
	return r, err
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

func aFromRR(rrs []dns.RR) []net.IP {
	var ips []net.IP
	for _, rr := range rrs {
		if a, ok := rr.(*dns.A); ok && a.A != nil {
			ips = append(ips, a.A)
		}
	}
	return ips
}

func aaaaFromRR(rrs []dns.RR) []net.IP {
	var ips []net.IP
	for _, rr := range rrs {
		if aaaa, ok := rr.(*dns.AAAA); ok && aaaa.AAAA != nil {
			ips = append(ips, aaaa.AAAA)
		}
	}
	return ips
}

func mxFromRR(rrs []dns.RR) []*net.MX {
	var mxs []*net.MX
	for _, rr := range rrs {
		if mx, ok := rr.(*dns.MX); ok {
			mxs = append(mxs, &net.MX{Host: mx.Mx, Pref: mx.Preference})
		}
	}
	return mxs
}

func txtFromRR(rrs []dns.RR) []string {
	var txts []string
	for _, rr := range rrs {
		if txt, ok := rr.(*dns.TXT); ok {
			txts = append(txts, strings.Join(txt.Txt, ""))
		}
	}
	return txts
}

func nsFromRR(rrs []dns.RR) []*net.NS {
	var nss []*net.NS
	for _, rr := range rrs {
		if ns, ok := rr.(*dns.NS); ok {
			nss = append(nss, &net.NS{Host: ns.Ns})
		}
	}
	return nss
}
