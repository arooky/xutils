package core

import (
	"context"
	"net"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestLookupServerA(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
	})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("桩 A 应成功：%+v", out)
	}
	if out.Report.Server != addr {
		t.Fatalf("server=%q", out.Report.Server)
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].Value != "192.0.2.1" {
		t.Fatalf("records=%+v", out.Report.Records)
	}
	both := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A", "AAAA"},
		Timeout: time.Second,
		Server:  addr,
	})
	if both.ExitCode != ExitOK || len(both.Report.Records) != 2 {
		t.Fatalf("桩 A+AAAA：%+v", both)
	}
}

func TestLookupServerAAAAAndMX(t *testing.T) {
	addr := dnstest.Start(t)
	aaaa := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"AAAA"},
		Timeout: time.Second,
		Server:  addr,
	})
	if aaaa.ExitCode != ExitOK || len(aaaa.Report.Records) != 1 || aaaa.Report.Records[0].Value != "2001:db8::1" {
		t.Fatalf("桩 AAAA：%+v", aaaa)
	}
	mx := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"MX"},
		Timeout: time.Second,
		Server:  addr,
	})
	if mx.ExitCode != ExitOK || mx.Report.Records[0].Value != "10 mail.dnsx-stub.test." {
		t.Fatalf("桩 MX：%+v", mx)
	}
	txt := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"TXT"},
		Timeout: time.Second,
		Server:  addr,
	})
	if txt.ExitCode != ExitOK || txt.Report.Records[0].Value != "dnsx-stub" {
		t.Fatalf("桩 TXT：%+v", txt)
	}
	ns := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"NS"},
		Timeout: time.Second,
		Server:  addr,
	})
	if ns.ExitCode != ExitOK || ns.Report.Records[0].Value != "ns.dnsx-stub.test." {
		t.Fatalf("桩 NS：%+v", ns)
	}
}

func TestLookupServerNXDOMAIN(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "nx.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("桩 NXDOMAIN：%+v", out)
	}
}

func TestLookupServerNoData(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "nodata.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeNoRecords {
		t.Fatalf("桩 NODATA：%+v", out)
	}
}

func TestLookupServerTimeout(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "slow.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: 80 * time.Millisecond,
		Server:  addr,
	})
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("桩超时应 124：%+v", out)
	}
}

func TestLookupServerDefaultStillSystem(t *testing.T) {
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A", "AAAA"},
		Timeout: 5 * time.Second,
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Server != "" {
		t.Fatalf("缺省不得写 server：%+v", out)
	}
}

func TestLookupServerInjectedExchange(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "injected.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  "192.0.2.53:53",
		Exchange: func(_ context.Context, server, name string, qtype uint16) ([]dns.RR, error) {
			if server != "192.0.2.53:53" || name != "injected.test" || qtype != dns.TypeA {
				t.Fatalf("exchange %s %s %d", server, name, qtype)
			}
			return []dns.RR{&dns.A{
				Hdr: dns.RR_Header{Name: dns.Fqdn(name), Rrtype: dns.TypeA, Class: dns.ClassINET},
				A:   net.ParseIP("192.0.2.9").To4(),
			}}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 || out.Report.Records[0].Value != "192.0.2.9" {
		t.Fatalf("注入 Exchange：%+v", out)
	}
}

func TestLookupServerPTR(t *testing.T) {
	addr := dnstest.Start(t)
	ip := Lookup(context.Background(), Options{
		Name:    "127.0.0.1",
		Types:   []string{"PTR"},
		Timeout: time.Second,
		Server:  addr,
	})
	if ip.ExitCode != ExitOK || ip.Report == nil || ip.Report.Name != "127.0.0.1" {
		t.Fatalf("桩 PTR IP：%+v", ip)
	}
	if len(ip.Report.Records) != 1 || ip.Report.Records[0].Type != "PTR" || ip.Report.Records[0].Value != dnstest.PtrIPv4Target {
		t.Fatalf("桩 PTR 目标：%+v", ip.Report.Records)
	}
	arpa := Lookup(context.Background(), Options{
		Name:    "1.0.0.127.in-addr.arpa",
		Types:   []string{"PTR"},
		Timeout: time.Second,
		Server:  addr,
	})
	if arpa.ExitCode != ExitOK || len(arpa.Report.Records) != 1 || arpa.Report.Records[0].Value != dnstest.PtrIPv4Target {
		t.Fatalf("桩 PTR arpa：%+v", arpa)
	}
	ttl := Lookup(context.Background(), Options{
		Name:    "127.0.0.1",
		Types:   []string{"PTR"},
		Timeout: time.Second,
		Server:  addr,
		ShowTTL: true,
	})
	if ttl.ExitCode != ExitOK || len(ttl.Report.Records) != 1 || ttl.Report.Records[0].TTL == nil || *ttl.Report.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("桩 PTR --ttl：%+v", ttl)
	}
}

func TestLookupServerSOA(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"SOA"},
		Timeout: time.Second,
		Server:  addr,
	})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("桩 SOA：%+v", out)
	}
	if len(out.Report.Records) != 1 {
		t.Fatalf("桩 SOA records：%+v", out.Report.Records)
	}
	rec := out.Report.Records[0]
	if rec.Type != "SOA" || rec.Value != dnstest.StubSOAValue {
		t.Fatalf("桩 SOA value：%+v", rec)
	}
	if rec.MName != dnstest.StubSOAMname || rec.RName != dnstest.StubSOARname {
		t.Fatalf("桩 SOA 名字：%+v", rec)
	}
	if rec.Serial == nil || *rec.Serial != dnstest.StubSOASerial {
		t.Fatalf("桩 SOA serial：%+v", rec)
	}
	if rec.Refresh == nil || *rec.Refresh != dnstest.StubSOARefresh || rec.Retry == nil || *rec.Retry != dnstest.StubSOARetry {
		t.Fatalf("桩 SOA refresh/retry：%+v", rec)
	}
	if rec.Expire == nil || *rec.Expire != dnstest.StubSOAExpire || rec.Minimum == nil || *rec.Minimum != dnstest.StubSOAMinimum {
		t.Fatalf("桩 SOA expire/minimum：%+v", rec)
	}
	if rec.TTL != nil {
		t.Fatalf("未开 --ttl 不得有 ttl：%+v", rec)
	}
	ttl := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"SOA"},
		Timeout: time.Second,
		Server:  addr,
		ShowTTL: true,
	})
	if ttl.ExitCode != ExitOK || len(ttl.Report.Records) != 1 || ttl.Report.Records[0].TTL == nil || *ttl.Report.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("桩 SOA --ttl：%+v", ttl)
	}
	if ttl.Report.Records[0].Serial == nil || *ttl.Report.Records[0].Serial != dnstest.StubSOASerial {
		t.Fatalf("桩 SOA --ttl 仍保留权威字段：%+v", ttl.Report.Records[0])
	}
}
