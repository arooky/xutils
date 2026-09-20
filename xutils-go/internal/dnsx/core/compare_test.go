package core

import (
	"context"
	"errors"
	"net"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestRecordsEqual(t *testing.T) {
	t.Parallel()
	a := []Record{{Type: "A", Value: "192.0.2.1"}, {Type: "AAAA", Value: "::1"}}
	b := []Record{{Type: "AAAA", Value: "::1"}, {Type: "A", Value: "192.0.2.1"}}
	if !RecordsEqual(a, b) {
		t.Fatal("顺序无关应相等")
	}
	if RecordsEqual(a, []Record{{Type: "A", Value: "192.0.2.1"}}) {
		t.Fatal("缺一条应不等")
	}
	if !RecordsEqual(nil, []Record{}) {
		t.Fatal("空与空应相等")
	}
	ttl1, ttl2 := uint32(300), uint32(60)
	if !RecordsEqual(
		[]Record{{Type: "A", Value: "192.0.2.1", TTL: &ttl1}},
		[]Record{{Type: "A", Value: "192.0.2.1", TTL: &ttl2}},
	) {
		t.Fatal("TTL 不同仍应视为同一 RDATA 集合")
	}
}

func TestCompareMatchStubAndInject(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("应 match：%+v %+v", out, out.Report)
	}
	if out.Report.System == nil || len(*out.Report.System) != 1 || (*out.Report.System)[0].Value != "192.0.2.1" {
		t.Fatalf("system=%+v", out.Report.System)
	}
	if len(out.Report.Records) != 1 || out.Report.Records[0].Value != "192.0.2.1" {
		t.Fatalf("records=%+v", out.Report.Records)
	}
	if out.Report.Server != addr {
		t.Fatalf("server=%q", out.Report.Server)
	}
}

func TestCompareMismatch(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("127.0.0.1")}, nil
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeMismatch {
		t.Fatalf("应 mismatch：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false：%+v", out.Report)
	}
}

func TestCompareTypeMX(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"MX"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		LookupMX: func(context.Context, string) ([]*net.MX, error) {
			return []*net.MX{{Host: "mail.dnsx-stub.test.", Pref: 10}}, nil
		},
	})
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("MX 应 match：%+v %+v", out, out.Report)
	}
}

func TestCompareBothEmptyMatch(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "nx.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, &net.DNSError{Err: "no such host", Name: "nx.dnsx-stub.test", IsNotFound: true}
		},
	})
	if out.ExitCode != ExitOK || out.Err != nil || out.Report.Match == nil || !*out.Report.Match {
		t.Fatalf("两侧 NXDOMAIN 空集合应 0：%+v", out)
	}
	if out.Report.System == nil || len(*out.Report.System) != 0 || len(out.Report.Records) != 0 {
		t.Fatalf("两侧应空：sys=%+v srv=%+v", out.Report.System, out.Report.Records)
	}
}

func TestCompareTimeout(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "slow.dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: 80 * time.Millisecond,
		Server:  addr,
		Compare: true,
		Lookup: func(ctx context.Context, _, _ string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	})
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("桩超时应 124：%+v", out)
	}
}

func TestCompareLookupFailed(t *testing.T) {
	addr := dnstest.Start(t)
	out := Lookup(context.Background(), Options{
		Name:    "dnsx-stub.test",
		Types:   []string{"A"},
		Timeout: time.Second,
		Server:  addr,
		Compare: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return nil, errors.New("server misbehaving")
		},
	})
	if out.ExitCode != ExitNo || out.Err == nil || out.Err.Code != CodeLookupFailed {
		t.Fatalf("系统侧失败应 lookup_failed：%+v", out)
	}
	if out.Report.Match == nil || *out.Report.Match {
		t.Fatalf("match 应为 false")
	}
}
