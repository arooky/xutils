package core

import (
	"context"
	"errors"
	"net"
	"os"
	"sync/atomic"
	"testing"
	"testing/synctest"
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
		if attempt.Status != AttemptCompleted || attempt.Records == nil || len(attempt.Records) != 0 {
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

// 0.12.3 的 TestRepeatTimeoutPreservesLegacyNullRecords 曾要求 records:null，
// 但正式 Schema 的两层 records 都是数组。用相同的首轮超时保留这个反例。
func TestRepeatTimeoutHistory(t *testing.T) {
	for _, tc := range []struct {
		name                   string
		success, repeat, limit int
	}{
		{"首轮超时", 0, 10, storeMemoryBytes},
		{"首轮超时溢写", 0, 10, 1},
		{"成功后到期", 1, 4, storeMemoryBytes},
		{"压缩尾段", 0, 18, storeMemoryBytes},
		{"成功后压缩并溢写", 1, 20, 1},
		{"最后一次超时", 1, 2, storeMemoryBytes},
	} {
		t.Run(tc.name, func(t *testing.T) {
			synctest.Test(t, func(t *testing.T) {
				root := t.TempDir()
				calls := 0
				out := Lookup(context.Background(), Options{
					Name: "synthetic.test", Types: []string{"A"}, Repeat: tc.repeat,
					Timeout: time.Second, HistoryMemoryBytes: tc.limit, TemporaryRoot: root,
					Lookup: func(ctx context.Context, _, _ string) ([]net.IP, error) {
						calls++
						if calls <= tc.success {
							return []net.IP{net.ParseIP("192.0.2.1")}, nil
						}
						<-ctx.Done()
						return nil, ctx.Err()
					},
				})
				r := out.Report
				if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout ||
					r == nil || r.Match == nil || *r.Match || r.ElapsedMs != 1000 || calls != tc.success+1 {
					t.Fatalf("共用期限内查询 %d 次，结果 %+v，报告 %+v", calls, out, r)
				}
				defer func() {
					if err := r.CloseHistory(); err != nil {
						t.Error(err)
					}
					if files, err := os.ReadDir(root); err != nil || len(files) != 0 {
						t.Errorf("历史未清理：%v %v", files, err)
					}
				}()
				if r.RepeatSummary == nil || r.Requested != tc.repeat || r.Completed != tc.success || r.WithRecords != tc.success {
					t.Fatalf("轮次统计错误：%+v", r.RepeatSummary)
				}
				if r.AttemptCount() != tc.repeat || (r.history.file != nil) != (tc.limit == 1) {
					t.Fatalf("历史长度或存储错误：%d，溢写 %t", r.AttemptCount(), r.history.file != nil)
				}
				check := func(i int, records []Record) {
					t.Helper()
					if i < tc.success {
						if len(records) != 1 || records[0].Value != "192.0.2.1" {
							t.Errorf("第 %d 次记录丢失：%#v", i+1, records)
						}
					} else if records == nil || len(records) != 0 {
						t.Errorf("第 %d 次空记录必须为 []，得到 %#v", i+1, records)
					}
				}
				check(0, r.Records)
				count := 0
				err := r.EachAttempt(func(i int, a Attempt) error {
					want := AttemptNotStarted
					if i < tc.success {
						want = AttemptCompleted
					} else if i == tc.success {
						want = AttemptTimeout
					}
					if a.Status != want {
						t.Errorf("第 %d 项状态应为 %s，得到 %s", i+1, want, a.Status)
					}
					check(i, a.Records)
					count++
					return nil
				})
				if err != nil || count != tc.repeat {
					t.Fatal(count, err)
				}
				if tc.repeat-calls > 16 && r.history.physical != calls+1 {
					t.Errorf("超时尾段未合并：%d 段", r.history.physical)
				}
			})
		})
	}
}

func TestRepeatTimeoutBetweenQueries(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		calls := 0
		out := Lookup(context.Background(), Options{
			Name: "synthetic.test", Types: []string{"A"}, Repeat: 3, Timeout: time.Second,
			Lookup: func(ctx context.Context, _, _ string) ([]net.IP, error) {
				calls++
				// 首个结果可用时，下一次查询已经没有预算。
				<-ctx.Done()
				return []net.IP{net.ParseIP("192.0.2.1")}, nil
			},
		})
		r := out.Report
		if calls != 1 || out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout ||
			r == nil || r.Match == nil || *r.Match || len(r.Records) != 1 || len(r.Attempts) != 3 {
			t.Fatalf("到期后不应再调用解析器：调用 %d 次，结果 %+v，报告 %+v", calls, out, r)
		}
		if r.RepeatSummary == nil || r.Requested != 3 || r.Completed != 1 || r.Attempts[0].Status != AttemptCompleted {
			t.Fatal(r)
		}
		for _, a := range r.Attempts[1:] {
			if a.Status != AttemptNotStarted || a.Records == nil || len(a.Records) != 0 {
				t.Fatalf("未执行的查询只保留空数组：%#v", a)
			}
		}
	})
}

// 截止时间已到，但计时器尚未通知 Done，Err 仍为 nil。
type expiredDeadline struct{ context.Context }

func (expiredDeadline) Deadline() (time.Time, bool) { return time.Unix(0, 0), true }

func TestRepeatDeadlineBeforeNotification(t *testing.T) {
	out := Lookup(expiredDeadline{context.Background()}, Options{
		Name: "synthetic.test", Types: []string{"A"}, Repeat: 2,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			t.Fatal("总预算已用完，不应再调用解析器")
			return nil, nil
		},
	})
	r := out.Report
	if out.ExitCode != ExitTimeout || r == nil || len(r.Attempts) != 2 ||
		r.Attempts[0].Status != AttemptNotStarted || r.Attempts[1].Status != AttemptNotStarted {
		t.Fatalf("未开始的查询不应计为单轮超时：%+v %+v", out, r)
	}
}

func TestRepeatTimeoutBeforeDeadline(t *testing.T) {
	calls := 0
	out := Lookup(context.Background(), Options{
		Name: "synthetic.test", Types: []string{"A"}, Repeat: 2, Timeout: time.Minute,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			calls++
			if calls == 1 {
				return nil, &net.DNSError{IsTimeout: true}
			}
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		},
	})
	r := out.Report
	if calls != 2 || out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout ||
		r == nil || r.Match == nil || *r.Match || r.Records == nil || len(r.Records) != 0 ||
		r.RepeatSummary == nil || r.Completed != 1 || len(r.Attempts) != 2 ||
		r.Attempts[0].Status != AttemptTimeout || r.Attempts[1].Status != AttemptCompleted ||
		r.Attempts[0].Records == nil || len(r.Attempts[0].Records) != 0 ||
		len(r.Attempts[1].Records) != 1 {
		t.Fatalf("单次超时后仍有预算：调用 %d 次，结果 %+v，报告 %+v", calls, out, r)
	}
}
