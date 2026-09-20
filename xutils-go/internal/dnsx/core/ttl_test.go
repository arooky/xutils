package core

import (
	"context"
	"net"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestLookupServerTTL(t *testing.T) {
	addr := dnstest.Start(t)
	with := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		ShowTTL: true,
	})
	if with.ExitCode != ExitOK || with.Report == nil || len(with.Report.Records) != 1 {
		t.Fatalf("桩 --ttl 应成功：%+v", with)
	}
	rec := with.Report.Records[0]
	if rec.Value != "192.0.2.1" || rec.TTL == nil || *rec.TTL != dnstest.StubTTL {
		t.Fatalf("应写入已知 TTL：%+v", rec)
	}

	omit := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
	})
	if omit.ExitCode != ExitOK || omit.Report == nil || len(omit.Report.Records) != 1 {
		t.Fatalf("未开 --ttl 应成功：%+v", omit)
	}
	if omit.Report.Records[0].TTL != nil {
		t.Fatalf("未开 flag 不得填 TTL：%+v", omit.Report.Records[0])
	}
}

func TestLookupServerTTLZeroStillPresent(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "zero.ttl.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  "192.0.2.53:53",
		ShowTTL: true,
		Exchange: func(_ context.Context, _, _ string, qtype uint16) ([]dns.RR, error) {
			if qtype != dns.TypeA {
				t.Fatalf("qtype=%d", qtype)
			}
			return []dns.RR{&dns.A{
				Hdr: dns.RR_Header{Name: "zero.ttl.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 0},
				A:   net.ParseIP("192.0.2.8").To4(),
			}}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 {
		t.Fatalf("TTL 0 应成功：%+v", out)
	}
	if out.Report.Records[0].TTL == nil || *out.Report.Records[0].TTL != 0 {
		t.Fatalf("TTL 0 不得省略：%+v", out.Report.Records[0])
	}
}

func TestLookupServerTTLPerRR(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "multi.ttl.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  "192.0.2.53:53",
		ShowTTL: true,
		Exchange: func(_ context.Context, _, _ string, _ uint16) ([]dns.RR, error) {
			return []dns.RR{
				&dns.A{
					Hdr: dns.RR_Header{Name: "multi.ttl.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 300},
					A:   net.ParseIP("192.0.2.1").To4(),
				},
				&dns.A{
					Hdr: dns.RR_Header{Name: "multi.ttl.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 60},
					A:   net.ParseIP("192.0.2.2").To4(),
				},
			}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 2 {
		t.Fatalf("两条 A：%+v", out)
	}
	if out.Report.Records[0].Value != "192.0.2.1" || out.Report.Records[0].TTL == nil || *out.Report.Records[0].TTL != 300 {
		t.Fatalf("第一条 TTL：%+v", out.Report.Records[0])
	}
	if out.Report.Records[1].Value != "192.0.2.2" || out.Report.Records[1].TTL == nil || *out.Report.Records[1].TTL != 60 {
		t.Fatalf("第二条 TTL：%+v", out.Report.Records[1])
	}
}

func TestCompareIgnoresTTL(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		ShowTTL: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("RDATA 相同应 match，不比 TTL：%+v %+v", out, out.Report)
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].TTL == nil || *out.Report.Records[0].TTL != dnstest.StubTTL {
		t.Fatalf("server 侧应有 TTL：%+v", out.Report.Records)
	}
	if out.Report.System == nil || len(*out.Report.System) != 1 || (*out.Report.System)[0].TTL != nil {
		t.Fatalf("系统侧不得编造 TTL：%+v", out.Report.System)
	}
}

func TestRepeatIgnoresTTLDiff(t *testing.T) {
	t.Parallel()
	var n int
	out := Lookup(context.Background(), Options{
		Name:    "repeat.ttl.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  "192.0.2.53:53",
		Repeat:  2,
		ShowTTL: true,
		Exchange: func(_ context.Context, _, _ string, _ uint16) ([]dns.RR, error) {
			n++
			ttl := uint32(300)
			if n == 2 {
				ttl = 60
			}
			return []dns.RR{&dns.A{
				Hdr: dns.RR_Header{Name: "repeat.ttl.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: ttl},
				A:   net.ParseIP("192.0.2.1").To4(),
			}}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("仅 TTL 不同仍应 match：%+v %+v", out, out.Report)
	}
	if len(out.Report.Attempts) != 2 {
		t.Fatalf("attempts=%d", len(out.Report.Attempts))
	}
	a0 := out.Report.Attempts[0].Records[0].TTL
	a1 := out.Report.Attempts[1].Records[0].TTL
	if a0 == nil || *a0 != 300 || a1 == nil || *a1 != 60 {
		t.Fatalf("各次仍应记录各自 TTL：%+v", out.Report.Attempts)
	}
}
