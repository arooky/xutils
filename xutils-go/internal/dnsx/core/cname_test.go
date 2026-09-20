package core

import (
	"context"
	"net"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func rrCNAME(name, target string) dns.RR {
	return &dns.CNAME{
		Hdr:    dns.RR_Header{Name: dns.Fqdn(name), Rrtype: dns.TypeCNAME, Class: dns.ClassINET},
		Target: dns.Fqdn(target),
	}
}

func rrA(name, ip string) dns.RR {
	return &dns.A{
		Hdr: dns.RR_Header{Name: dns.Fqdn(name), Rrtype: dns.TypeA, Class: dns.ClassINET},
		A:   net.ParseIP(ip).To4(),
	}
}

func TestCnameChainFromAnswer(t *testing.T) {
	t.Parallel()
	got := cnameChainFromAnswer([]dns.RR{
		rrCNAME("alias.dnsx-stub.test.", "hop.dnsx-stub.test."),
		rrCNAME("hop.dnsx-stub.test.", "dnsx-stub.test."),
		rrA("dnsx-stub.test.", "192.0.2.1"),
	})
	if len(got) != 2 || got[0] != "hop.dnsx-stub.test." || got[1] != "dnsx-stub.test." {
		t.Fatalf("顺序：%v", got)
	}
	if got := cnameChainFromAnswer(nil); len(got) != 0 {
		t.Fatalf("空 Answer：%v", got)
	}
}

func TestCnameChainLoopStops(t *testing.T) {
	t.Parallel()
	got := cnameChainFromAnswer([]dns.RR{
		rrCNAME("a.test.", "b.test."),
		rrCNAME("b.test.", "a.test."),
		rrCNAME("a.test.", "b.test."),
	})
	if len(got) != 2 || got[0] != "b.test." || got[1] != "a.test." {
		t.Fatalf("环路应在目标重复时停：%v", got)
	}
}

func TestCnameChainMaxHops(t *testing.T) {
	t.Parallel()
	var rrs []dns.RR
	for i := 0; i < 20; i++ {
		rrs = append(rrs, rrCNAME("n.test.", "t"+string(rune('a'+i))+".test."))
	}
	got := cnameChainFromAnswer(rrs)
	if len(got) != maxCNAMEHops {
		t.Fatalf("上限 %d，得到 %d", maxCNAMEHops, len(got))
	}
}

func TestMergeCNAMEChainFirstSeen(t *testing.T) {
	t.Parallel()
	a := []string{"hop.dnsx-stub.test.", "dnsx-stub.test."}
	aaaa := []string{"dnsx-stub.test.", "other.test."}
	got := mergeCNAMEChain(a, aaaa)
	if len(got) != 3 || got[0] != "hop.dnsx-stub.test." || got[1] != "dnsx-stub.test." || got[2] != "other.test." {
		t.Fatalf("首次出现去重：%v", got)
	}
}

func TestLookupServerCNAMEFlag(t *testing.T) {
	addr := dnstest.Start(t)
	off := Lookup(context.Background(), Options{
		Name:    "alias.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
	})
	if off.ExitCode != ExitOK || off.Report == nil || off.Report.CNAME != nil {
		t.Fatalf("未开 --cname 应省略：%+v", off.Report)
	}
	if len(off.Report.Records) != 1 || off.Report.Records[0].Type != "A" || off.Report.Records[0].Value != "192.0.2.1" {
		t.Fatalf("records 仍是 A：%+v", off.Report.Records)
	}

	on := Lookup(context.Background(), Options{
		Name:      "alias.dnsx-stub.test",
		Types:     []string{"A"},
		Timeout:   time.Second,
		Server:    addr,
		ShowCNAME: true,
	})
	if on.ExitCode != ExitOK || on.Report == nil || on.Report.CNAME == nil {
		t.Fatalf("开 --cname 应有链：%+v", on)
	}
	if len(*on.Report.CNAME) != 1 || (*on.Report.CNAME)[0] != "dnsx-stub.test." {
		t.Fatalf("cname=%v", *on.Report.CNAME)
	}
	if len(on.Report.Records) != 1 || on.Report.Records[0].Type != "A" {
		t.Fatalf("records 不得含 CNAME：%+v", on.Report.Records)
	}

	empty := Lookup(context.Background(), Options{
		Name:      "dnsx-stub.test",
		Types:     []string{"A"},
		Timeout:   time.Second,
		Server:    addr,
		ShowCNAME: true,
	})
	if empty.ExitCode != ExitOK || empty.Report.CNAME == nil || len(*empty.Report.CNAME) != 0 {
		t.Fatalf("无链仍应出现空数组：%+v", empty.Report)
	}
}

func TestLookupServerTypeCNAMEDoesNotFollowA(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "alias.dnsx-stub.test",
		Types:   []string{"CNAME"},
		Timeout: time.Second,
		Server:  addr,
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 {
		t.Fatalf("--type CNAME：%+v", out)
	}
	if out.Report.Records[0].Type != "CNAME" || out.Report.Records[0].Value != "dnsx-stub.test." {
		t.Fatalf("records=%+v", out.Report.Records)
	}
	if out.Report.CNAME != nil {
		t.Fatalf("--type CNAME 不得填 cname[]：%+v", out.Report.CNAME)
	}
}

func TestLookupCNAMEFlagWithoutServerOmits(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:      "localhost",
		Types:     []string{"A"},
		Timeout:   time.Second,
		ShowCNAME: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.CNAME != nil {
		t.Fatalf("系统通道 --cname 应省略：%+v", out.Report)
	}
}

func TestLookupInjectedCNAME(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "alias.test",
		Types:   []string{"CNAME"},
		Timeout: time.Second,
		LookupCNAME: func(_ context.Context, name string) (string, error) {
			if name != "alias.test" {
				t.Fatalf("name=%s", name)
			}
			return "target.test.", nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 || out.Report.Records[0].Value != "target.test." {
		t.Fatalf("注入 CNAME：%+v", out)
	}

	nodata := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"CNAME"},
		Timeout: time.Second,
		LookupCNAME: func(context.Context, string) (string, error) {
			return "localhost.", nil
		},
	})
	if nodata.ExitCode != ExitNo || nodata.Err == nil || nodata.Err.Code != CodeNoRecords {
		t.Fatalf("自身规范名应 NODATA：%+v", nodata)
	}

	nx := Lookup(context.Background(), Options{
		Name:    "no-such-host.invalid",
		Types:   []string{"CNAME"},
		Timeout: time.Second,
		LookupCNAME: func(context.Context, string) (string, error) {
			return "", &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		},
	})
	if nx.ExitCode != ExitNotFound || nx.Err == nil || nx.Err.Code != CodeNotFound {
		t.Fatalf("应 NXDOMAIN：%+v", nx)
	}
}

func TestLookupCNAMEMustNotCallIP(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "alias.test",
		Types:   []string{"CNAME"},
		Timeout: time.Second,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("CNAME 不得走 LookupIP")
			return nil, nil
		},
		LookupCNAME: func(context.Context, string) (string, error) {
			return "target.test.", nil
		},
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("CNAME：%+v", out)
	}
}

func TestLookupCompareCNAMEDoesNotAffectMatch(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:      "alias.dnsx-stub.test",
		Types:     []string{"A"},
		Timeout:   time.Second,
		Server:    addr,
		Compare:   true,
		ShowCNAME: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("比较仍只看 A：%+v", out)
	}
	if out.Report.CNAME == nil || len(*out.Report.CNAME) != 1 {
		t.Fatalf("比较模式 server 侧应附链：%+v", out.Report.CNAME)
	}
}

func TestLookupServerTwoHopCNAME(t *testing.T) {
	h := dns.HandlerFunc(func(w dns.ResponseWriter, r *dns.Msg) {
		m := new(dns.Msg)
		m.SetReply(r)
		if len(r.Question) == 0 {
			_ = w.WriteMsg(m)
			return
		}
		q := r.Question[0]
		if dns.Fqdn(q.Name) != "alias2.dnsx-stub.test." || q.Qtype != dns.TypeA {
			m.Rcode = dns.RcodeNameError
			_ = w.WriteMsg(m)
			return
		}
		m.Answer = append(m.Answer,
			rrCNAME("alias2.dnsx-stub.test.", "hop.dnsx-stub.test."),
			rrCNAME("hop.dnsx-stub.test.", "dnsx-stub.test."),
			rrA("dnsx-stub.test.", "192.0.2.1"),
		)
		_ = w.WriteMsg(m)
	})
	addr, stop, err := dnstest.Listen(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)
	out := Lookup(context.Background(), Options{
		Name:      "alias2.dnsx-stub.test",
		Types:     []string{"A"},
		Timeout:   time.Second,
		Server:    addr,
		ShowCNAME: true,
	})
	if out.ExitCode != ExitOK || out.Report.CNAME == nil {
		t.Fatalf("两跳：%+v", out)
	}
	got := *out.Report.CNAME
	if len(got) != 2 || got[0] != "hop.dnsx-stub.test." || got[1] != "dnsx-stub.test." {
		t.Fatalf("两跳顺序：%v", got)
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].Type != "A" {
		t.Fatalf("records 仍是 A：%+v", out.Report.Records)
	}
}
