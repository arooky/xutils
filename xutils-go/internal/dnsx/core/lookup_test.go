package core

import (
	"context"
	"errors"
	"net"
	"testing"
	"time"
)

func TestLookupInjectedSuccess(t *testing.T) {
	t.Parallel()
	fixed := time.Date(2026, 9, 16, 12, 0, 0, 0, time.UTC)
	n := 0
	now := func() time.Time {
		n++
		return fixed.Add(time.Duration(n) * time.Millisecond)
	}
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A", "AAAA"},
		Timeout: time.Second,
		Now:     now,
		Lookup: func(ctx context.Context, network, host string) ([]net.IP, error) {
			if network != "ip" || host != "localhost" {
				t.Fatalf("lookup %s %s", network, host)
			}
			return []net.IP{
				net.ParseIP("::1"),
				net.ParseIP("127.0.0.1"),
				net.ParseIP("127.0.0.1"),
			}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report == nil {
		t.Fatalf("应成功：%+v", out)
	}
	if len(out.Report.Records) != 2 {
		t.Fatalf("去重后两条：%+v", out.Report.Records)
	}
	if out.Report.Records[0].Type != "A" || out.Report.Records[0].Value != "127.0.0.1" {
		t.Fatalf("A 应在前：%+v", out.Report.Records)
	}
	if out.Report.Records[1].Type != "AAAA" || out.Report.Records[1].Value != "::1" {
		t.Fatalf("AAAA：%+v", out.Report.Records)
	}
	if out.Report.ElapsedMs <= 0 {
		t.Fatalf("elapsed=%v", out.Report.ElapsedMs)
	}
}

func TestLookupInjectedTypeAOnly(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A"},
		Timeout: time.Second,
		Lookup: func(ctx context.Context, network, host string) ([]net.IP, error) {
			if network != "ip4" {
				t.Fatalf("network=%s", network)
			}
			return []net.IP{net.ParseIP("127.0.0.1"), net.ParseIP("::1")}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 || out.Report.Records[0].Type != "A" {
		t.Fatalf("仅 A：%+v", out)
	}
}

func TestLookupInjectedNXDOMAIN(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "no-such-host.invalid",
		Types:   []string{"A", "AAAA"},
		Timeout: time.Second,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		},
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("应 NXDOMAIN：%+v", out)
	}
	if out.Report == nil || len(out.Report.Records) != 0 {
		t.Fatalf("result 仍在、records 空：%+v", out.Report)
	}
}

func TestLookupInjectedNoRecords(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"AAAA"},
		Timeout: time.Second,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{}, nil
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeNoRecords {
		t.Fatalf("应 no_records：%+v", out)
	}
}

func TestLookupInjectedTimeout(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "slow.example",
		Types:   []string{"A"},
		Timeout: 50 * time.Millisecond,
		Lookup: func(ctx context.Context, network, host string) ([]net.IP, error) {
			<-ctx.Done()
			return nil, ctx.Err()
		},
	})
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("应 124：%+v", out)
	}
}

func TestLookupInjectedServfail(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "broken.example",
		Timeout: time.Second,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, errors.New("dns: server misbehaving")
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeLookupFailed {
		t.Fatalf("应 lookup_failed：%+v", out)
	}
}

func TestLookupLocalhost(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	out := Lookup(ctx, Options{Name: "localhost", Types: []string{"A", "AAAA"}, Timeout: 5 * time.Second})
	if out.ExitCode != ExitOK || out.Report == nil || len(out.Report.Records) == 0 {
		t.Fatalf("localhost 应有记录：%+v", out)
	}
	for _, rec := range out.Report.Records {
		ip := net.ParseIP(rec.Value)
		if ip == nil || !ip.IsLoopback() {
			t.Fatalf("应是环回：%+v", rec)
		}
	}
}

func TestClassifyLookupErrCanceled(t *testing.T) {
	t.Parallel()
	code, exit, _ := classifyLookupErr(context.Canceled)
	if exit != ExitInterrupted || code != "" {
		t.Fatalf("cancel → %s %d", code, exit)
	}
}

func TestLookupInjectedMX(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"MX"},
		Timeout: time.Second,
		LookupMX: func(context.Context, string) ([]*net.MX, error) {
			return []*net.MX{
				{Host: "b.mail.localhost", Pref: 20},
				{Host: "a.mail.localhost", Pref: 10},
				{Host: "a.mail.localhost", Pref: 10},
			}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 2 {
		t.Fatalf("MX 去重排序：%+v", out)
	}
	if out.Report.Types[0] != "MX" {
		t.Fatalf("types=%v", out.Report.Types)
	}
	if out.Report.Records[0].Type != "MX" || out.Report.Records[0].Value != "10 a.mail.localhost" {
		t.Fatalf("低 preference 在前：%+v", out.Report.Records)
	}
	if out.Report.Records[1].Value != "20 b.mail.localhost" {
		t.Fatalf("第二条：%+v", out.Report.Records)
	}
}

func TestLookupInjectedMXNoRecords(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"MX"},
		Timeout: time.Second,
		LookupMX: func(context.Context, string) ([]*net.MX, error) {
			return []*net.MX{}, nil
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeNoRecords {
		t.Fatalf("应 no_records：%+v", out)
	}
}

func TestLookupInjectedMXNXDOMAIN(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "no-such-host.invalid",
		Types:   []string{"MX"},
		Timeout: time.Second,
		LookupMX: func(context.Context, string) ([]*net.MX, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		},
	})
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("应 NXDOMAIN：%+v", out)
	}
}

func TestLookupInjectedTXT(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"TXT"},
		Timeout: time.Second,
		LookupTXT: func(context.Context, string) ([]string, error) {
			return []string{"v=spf1 -all", "hello"}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 2 {
		t.Fatalf("TXT：%+v", out)
	}
	if out.Report.Records[0].Type != "TXT" || out.Report.Records[0].Value != "hello" {
		t.Fatalf("TXT 升序：%+v", out.Report.Records)
	}
}

func TestLookupInjectedNS(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"NS"},
		Timeout: time.Second,
		LookupNS: func(context.Context, string) ([]*net.NS, error) {
			return []*net.NS{{Host: "ns2.localhost"}, {Host: "ns1.localhost"}}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 2 {
		t.Fatalf("NS：%+v", out)
	}
	if out.Report.Records[0].Type != "NS" || out.Report.Records[0].Value != "ns1.localhost" {
		t.Fatalf("NS 升序：%+v", out.Report.Records)
	}
}

func TestLookupMXMustNotCallIP(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"MX"},
		Timeout: time.Second,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("MX 不得走 LookupIP")
			return nil, nil
		},
		LookupMX: func(context.Context, string) ([]*net.MX, error) {
			return []*net.MX{{Host: "mail.localhost", Pref: 10}}, nil
		},
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("MX：%+v", out)
	}
}

func TestLookupInjectedPTR(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "127.0.0.1",
		Types:   []string{"PTR"},
		Timeout: time.Second,
		LookupAddr: func(_ context.Context, addr string) ([]string, error) {
			if addr != "127.0.0.1" {
				t.Fatalf("LookupAddr 应得 IP，得到 %q", addr)
			}
			return []string{"localhost."}, nil
		},
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("PTR 不得走 LookupIP")
			return nil, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 {
		t.Fatalf("PTR：%+v", out)
	}
	if out.Report.Name != "127.0.0.1" || out.Report.Records[0].Type != "PTR" || out.Report.Records[0].Value != "localhost." {
		t.Fatalf("PTR 记录：%+v", out.Report)
	}
	arpa := Lookup(context.Background(), Options{
		Name:    "1.0.0.127.in-addr.arpa",
		Types:   []string{"PTR"},
		Timeout: time.Second,
		LookupAddr: func(_ context.Context, addr string) ([]string, error) {
			if addr != "127.0.0.1" {
				t.Fatalf("arpa 应还原为 IP，得到 %q", addr)
			}
			return []string{"localhost."}, nil
		},
	})
	if arpa.ExitCode != ExitOK || arpa.Report.Name != "1.0.0.127.in-addr.arpa" || arpa.Report.Records[0].Value != "localhost." {
		t.Fatalf("arpa PTR：%+v", arpa)
	}
}

func TestLookupIPLiteralNotAutoPTR(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "127.0.0.1",
		Types:   []string{"A", "AAAA"},
		Timeout: time.Second,
		Lookup: func(_ context.Context, network, host string) ([]net.IP, error) {
			if host != "127.0.0.1" {
				t.Fatalf("默认通道应得字面量，得到 %q", host)
			}
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
		LookupAddr: func(context.Context, string) ([]string, error) {
			t.Fatal("默认 A/AAAA 不得走 LookupAddr")
			return nil, nil
		},
		LookupSOA: func(context.Context, string) ([]SOAData, error) {
			t.Fatal("默认 A/AAAA 不得走 LookupSOA")
			return nil, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 || out.Report.Records[0].Type != "A" || out.Report.Records[0].Value != "127.0.0.1" {
		t.Fatalf("IP 字面量默认仍为 A：%+v", out)
	}
}

func TestLookupInjectedSOA(t *testing.T) {
	t.Parallel()
	want := SOAData{
		MName:   "ns.example.",
		RName:   "hostmaster.example.",
		Serial:  2026010101,
		Refresh: 3600,
		Retry:   600,
		Expire:  86400,
		Minimum: 300,
	}
	out := Lookup(context.Background(), Options{
		Name:    "example.",
		Types:   []string{"SOA"},
		Timeout: time.Second,
		LookupSOA: func(_ context.Context, name string) ([]SOAData, error) {
			if name != "example." {
				t.Fatalf("LookupSOA 应得查询名，得到 %q", name)
			}
			return []SOAData{want}, nil
		},
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("SOA 不得走 LookupIP")
			return nil, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 {
		t.Fatalf("SOA：%+v", out)
	}
	rec := out.Report.Records[0]
	if rec.Type != "SOA" || rec.MName != want.MName || rec.RName != want.RName {
		t.Fatalf("SOA 名字字段：%+v", rec)
	}
	if rec.Serial == nil || *rec.Serial != want.Serial || rec.Refresh == nil || *rec.Refresh != want.Refresh {
		t.Fatalf("SOA serial/refresh：%+v", rec)
	}
	if rec.Retry == nil || *rec.Retry != want.Retry || rec.Expire == nil || *rec.Expire != want.Expire || rec.Minimum == nil || *rec.Minimum != want.Minimum {
		t.Fatalf("SOA retry/expire/minimum：%+v", rec)
	}
	if rec.Value != FormatSOAValue(want) {
		t.Fatalf("SOA value=%q", rec.Value)
	}

	empty := Lookup(context.Background(), Options{
		Name:    "nodata.example.",
		Types:   []string{"SOA"},
		Timeout: time.Second,
		LookupSOA: func(context.Context, string) ([]SOAData, error) {
			return nil, nil
		},
	})
	if empty.ExitCode != ExitNo || empty.Err == nil || empty.Err.Code != CodeNoRecords {
		t.Fatalf("SOA NODATA：%+v", empty)
	}

	nx := Lookup(context.Background(), Options{
		Name:    "nx.example.",
		Types:   []string{"SOA"},
		Timeout: time.Second,
		LookupSOA: func(context.Context, string) ([]SOAData, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "nx.example.", IsNotFound: true}
		},
	})
	if nx.ExitCode != ExitNotFound || nx.Err == nil || nx.Err.Code != CodeNotFound {
		t.Fatalf("SOA NXDOMAIN：%+v", nx)
	}
}
