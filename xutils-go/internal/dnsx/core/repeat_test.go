package core

import (
	"context"
	"errors"
	"net"
	"sync/atomic"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestRepeatMatchInjected(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A"},
		Timeout: time.Second,
		Repeat:  2,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("两次相同应 0：%+v %+v", out, out.Report)
	}
	if len(out.Report.Attempts) != 2 {
		t.Fatalf("attempts 长度：%d", len(out.Report.Attempts))
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].Value != "127.0.0.1" {
		t.Fatalf("records 取第一次：%+v", out.Report.Records)
	}
	if out.Report.System != nil {
		t.Fatalf("非比较不得填 system：%+v", out.Report.System)
	}
}

func TestRepeatMismatchInjected(t *testing.T) {
	t.Parallel()
	var n atomic.Int32
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A"},
		Timeout: time.Second,
		Repeat:  2,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			if n.Add(1) == 1 {
				return []net.IP{net.ParseIP("192.0.2.1")}, nil
			}
			return []net.IP{net.ParseIP("192.0.2.99")}, nil
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeMismatch {
		t.Fatalf("两次不同应 mismatch：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false：%+v", out.Report)
	}
	if len(out.Report.Attempts) != 2 {
		t.Fatalf("attempts=%d", len(out.Report.Attempts))
	}
	if out.Report.Attempts[0].Records[0].Value != "192.0.2.1" || out.Report.Attempts[1].Records[0].Value != "192.0.2.99" {
		t.Fatalf("attempts=%+v", out.Report.Attempts)
	}
}

func TestRepeatBothEmptyMatch(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "no-such-host.invalid",
		Types:   []string{"A"},
		Timeout: time.Second,
		Repeat:  2,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "no-such-host.invalid", IsNotFound: true}
		},
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("两次 NXDOMAIN 空集合应 0：%+v", out)
	}
	if out.Report.Records == nil || len(out.Report.Records) != 0 || len(out.Report.Attempts) != 2 {
		t.Fatalf("应空 records + 两次 attempts：%+v", out.Report)
	}
	for _, attempt := range out.Report.Attempts {
		if attempt.Records == nil || len(attempt.Records) != 0 {
			t.Fatalf("NXDOMAIN 应保留空集合：%+v", out.Report.Attempts)
		}
	}
}

func TestRepeatLookupFailed(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name:    "localhost",
		Types:   []string{"A"},
		Timeout: time.Second,
		Repeat:  2,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, errors.New("server misbehaving")
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeLookupFailed {
		t.Fatalf("失败应 lookup_failed：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false")
	}
}

func TestRepeatStubMatch(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Repeat:  2,
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("桩两次相同应 0：%+v %+v", out, out.Report)
	}
	if len(out.Report.Attempts) != 2 || out.Report.Server != addr {
		t.Fatalf("attempts/server：%+v", out.Report)
	}
}

func TestRepeatStubMismatch(t *testing.T) {
	t.Parallel()
	var n atomic.Int32
	out := Lookup(context.Background(), Options{
		Name:    "flip.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  "127.0.0.1:5353",
		Repeat:  2,
		Exchange: func(_ context.Context, _, _ string, qtype uint16) ([]dns.RR, error) {
			if qtype != dns.TypeA {
				return nil, nil
			}
			ip := net.ParseIP("192.0.2.1").To4()
			if n.Add(1) > 1 {
				ip = net.ParseIP("192.0.2.99").To4()
			}
			return []dns.RR{&dns.A{
				Hdr: dns.RR_Header{Name: "flip.dnsx-stub.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 0},
				A:   ip,
			}}, nil
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeMismatch {
		t.Fatalf("按次变化应 mismatch：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false")
	}
	if len(out.Report.Attempts) != 2 {
		t.Fatalf("attempts=%d", len(out.Report.Attempts))
	}
}

func TestRepeatWithCNAMEUsesFirst(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:      "alias.dnsx-stub.test",
		Types:     []string{"A"},
		Timeout:   time.Second,
		Server:    addr,
		ShowCNAME: true,
		Repeat:    2,
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("应 match：%+v %+v", out, out.Report)
	}
	if out.Report.CNAME == nil || len(*out.Report.CNAME) != 1 || (*out.Report.CNAME)[0] != "dnsx-stub.test." {
		t.Fatalf("cname 取第一次：%+v", out.Report.CNAME)
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].Type != "A" {
		t.Fatalf("records 仍是 A：%+v", out.Report.Records)
	}
}

func TestRepeatTimeout(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "slow.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: 80 * time.Millisecond,
		Server:  addr,
		Repeat:  2,
	})
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("超时应 124：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false")
	}
}

// 旧版lookupChannel先把无记录置空slice，再复制成nil；JSON必须保留records:null。
func TestRepeatTimeoutPreservesLegacyNullRecords(t *testing.T) {
	for _, limit := range []int{1, storeMemoryBytes} {
		out := Lookup(context.Background(), Options{Name: "synthetic.test", Types: []string{"A"}, Repeat: 10, Timeout: time.Millisecond, HistoryMemoryBytes: limit, TemporaryRoot: t.TempDir(), Lookup: func(ctx context.Context, _, _ string) ([]net.IP, error) { <-ctx.Done(); return nil, ctx.Err() }})
		if out.ExitCode != ExitTimeout || out.Report.AttemptCount() != 10 {
			t.Fatalf("%+v", out)
		}
		count := 0
		if err := out.Report.EachAttempt(func(_ int, a Attempt) error {
			count++
			if a.Records != nil {
				t.Fatalf("超时历史必须保持nil记录，得到%#v", a.Records)
			}
			return nil
		}); err != nil || count != 10 {
			t.Fatal(count, err)
		}
		if err := out.Report.CloseHistory(); err != nil {
			t.Fatal(err)
		}
	}
}
