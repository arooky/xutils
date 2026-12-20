package core

import (
	"context"
	"encoding/json"
	"fmt"
	"net"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/miekg/dns"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func writerNet(w dns.ResponseWriter) string {
	if w.LocalAddr() != nil && w.LocalAddr().Network() == "udp" {
		return "udp"
	}
	return "tcp"
}

func TestWireQtypesNXDOMAINAndNodata(t *testing.T) {
	var udpN, tcpN atomic.Int32
	var mu sync.Mutex
	var qtypes []uint16
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		if writerNet(w) == "udp" {
			udpN.Add(1)
		} else {
			tcpN.Add(1)
		}
		if len(r.Question) > 0 {
			mu.Lock()
			qtypes = append(qtypes, r.Question[0].Qtype)
			mu.Unlock()
		}
		dnstest.Handler(w, r)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	cases := []struct {
		name string
		q    uint16
		typ  string
	}{
		{"dnsx-stub.test", dns.TypeA, "A"},
		{"dnsx-stub.test", dns.TypeAAAA, "AAAA"},
		{"dnsx-stub.test", dns.TypeMX, "MX"},
		{"dnsx-stub.test", dns.TypeTXT, "TXT"},
		{"dnsx-stub.test", dns.TypeNS, "NS"},
		{"alias.dnsx-stub.test", dns.TypeCNAME, "CNAME"},
		{"127.0.0.1", dns.TypePTR, "PTR"},
		{"dnsx-stub.test", dns.TypeSOA, "SOA"},
	}
	for _, tc := range cases {
		out := Lookup(context.Background(), Options{
			Name: tc.name, Types: []string{tc.typ}, Timeout: 2 * time.Second, Server: addr,
		})
		if out.ExitCode != ExitOK || len(out.Report.Records) == 0 || out.Report.Records[0].Type != tc.typ {
			t.Fatalf("%s 应成功：%+v", tc.typ, out)
		}
	}
	if udpN.Load() != int32(len(cases)) || tcpN.Load() != 0 {
		t.Fatalf("应只走 UDP：udp=%d tcp=%d", udpN.Load(), tcpN.Load())
	}
	mu.Lock()
	gotTypes := append([]uint16(nil), qtypes...)
	mu.Unlock()
	want := []uint16{dns.TypeA, dns.TypeAAAA, dns.TypeMX, dns.TypeTXT, dns.TypeNS, dns.TypeCNAME, dns.TypePTR, dns.TypeSOA}
	if len(gotTypes) != len(want) {
		t.Fatalf("问句类型：%v", gotTypes)
	}
	for i, q := range want {
		if gotTypes[i] != q {
			t.Fatalf("第 %d 个问句 %d，期望 %d", i, gotTypes[i], q)
		}
	}

	nx := Lookup(context.Background(), Options{
		Name: "nx.dnsx-stub.test", Types: []string{"A"}, Timeout: time.Second, Server: addr,
	})
	if nx.ExitCode != ExitNotFound || nx.Err == nil || nx.Err.Code != CodeNotFound {
		t.Fatalf("NXDOMAIN 应为 4：%+v", nx)
	}
	nd := Lookup(context.Background(), Options{
		Name: "nodata.dnsx-stub.test", Types: []string{"TXT"}, Timeout: time.Second, Server: addr,
	})
	if nd.ExitCode != ExitNo || nd.Err == nil || nd.Err.Code != CodeNoRecords {
		t.Fatalf("NODATA 应为 1：%+v", nd)
	}
}

func TestWireFamilyEmptyMixedAndDup(t *testing.T) {
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		m := new(dns.Msg)
		m.SetReply(r)
		if len(r.Question) == 0 {
			_ = w.WriteMsg(m)
			return
		}
		q := r.Question[0]
		name := dns.Fqdn(q.Name)
		switch name {
		case "only-a.dnsx-stub.test.":
			if q.Qtype == dns.TypeA {
				m.Answer = append(m.Answer, &dns.A{
					Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 10},
					A:   net.ParseIP("192.0.2.9").To4(),
				})
			}
		case "only-aaaa.dnsx-stub.test.":
			if q.Qtype == dns.TypeAAAA {
				m.Answer = append(m.Answer, &dns.AAAA{
					Hdr:  dns.RR_Header{Name: name, Rrtype: dns.TypeAAAA, Class: dns.ClassINET, Ttl: 10},
					AAAA: net.ParseIP("2001:db8::9"),
				})
			}
		case "mixed.dnsx-stub.test.":
			if q.Qtype == dns.TypeA {
				m.Answer = append(m.Answer,
					&dns.CNAME{Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeCNAME, Class: dns.ClassINET, Ttl: 10}, Target: "dnsx-stub.test."},
					&dns.TXT{Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeTXT, Class: dns.ClassINET, Ttl: 10}, Txt: []string{"nope"}},
					&dns.A{Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 10}, A: net.ParseIP("192.0.2.7").To4()},
					&dns.A{Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 11}, A: net.ParseIP("192.0.2.7").To4()},
					&dns.A{Hdr: dns.RR_Header{Name: name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 12}, A: net.ParseIP("192.0.2.8").To4()},
				)
			}
		case "gone-a.dnsx-stub.test.":
			if q.Qtype == dns.TypeA {
				m.Rcode = dns.RcodeNameError
			}
		default:
			m.Rcode = dns.RcodeNameError
		}
		_ = w.WriteMsg(m)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	onlyA := Lookup(context.Background(), Options{
		Name: "only-a.dnsx-stub.test", Types: []string{"A", "AAAA"}, Timeout: time.Second, Server: addr,
	})
	if onlyA.ExitCode != ExitOK || len(onlyA.Report.Records) != 1 || onlyA.Report.Records[0].Type != "A" {
		t.Fatalf("仅 A 一族应成功：%+v", onlyA.Report)
	}
	onlyAAAA := Lookup(context.Background(), Options{
		Name: "only-aaaa.dnsx-stub.test", Types: []string{"A", "AAAA"}, Timeout: time.Second, Server: addr,
	})
	if onlyAAAA.ExitCode != ExitOK || len(onlyAAAA.Report.Records) != 1 || onlyAAAA.Report.Records[0].Type != "AAAA" {
		t.Fatalf("仅 AAAA 一族应成功：%+v", onlyAAAA.Report)
	}
	bothEmpty := Lookup(context.Background(), Options{
		Name: "empty.dnsx-stub.test", Types: []string{"A", "AAAA"}, Timeout: time.Second, Server: addr,
	})
	if bothEmpty.ExitCode != ExitNotFound {
		t.Fatalf("未知名应为 NXDOMAIN：%+v", bothEmpty)
	}

	var aaaaAfterNX atomic.Int32
	// gone-a 的 A 为 NXDOMAIN 时不得再发 AAAA。上面的桩对 AAAA 会落到 default NXDOMAIN，用计数桩重测。
	h2 := func(w dns.ResponseWriter, r *dns.Msg) {
		m := new(dns.Msg)
		m.SetReply(r)
		if len(r.Question) > 0 && r.Question[0].Qtype == dns.TypeAAAA {
			aaaaAfterNX.Add(1)
		}
		if len(r.Question) > 0 && r.Question[0].Qtype == dns.TypeA {
			m.Rcode = dns.RcodeNameError
		}
		_ = w.WriteMsg(m)
	}
	addr2, stop2, err := dnstest.ListenBoth(h2)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop2)
	nx := Lookup(context.Background(), Options{
		Name: "gone-a.dnsx-stub.test", Types: []string{"A", "AAAA"}, Timeout: time.Second, Server: addr2,
	})
	if nx.ExitCode != ExitNotFound || aaaaAfterNX.Load() != 0 {
		t.Fatalf("A NXDOMAIN 后不应查 AAAA：exit=%d aaaa=%d", nx.ExitCode, aaaaAfterNX.Load())
	}

	mixed := Lookup(context.Background(), Options{
		Name: "mixed.dnsx-stub.test", Types: []string{"A"}, Timeout: time.Second, Server: addr, ShowCNAME: true, ShowTTL: true,
	})
	if mixed.ExitCode != ExitOK || len(mixed.Report.Records) != 2 {
		t.Fatalf("混合 Answer 去重后应两条 A：%+v", mixed.Report)
	}
	if mixed.Report.Records[0].Value != "192.0.2.7" || mixed.Report.Records[1].Value != "192.0.2.8" {
		t.Fatalf("顺序与去重：%+v", mixed.Report.Records)
	}
	if mixed.Report.Records[0].TTL == nil || *mixed.Report.Records[0].TTL != 10 {
		t.Fatalf("重复 A 保留首次 TTL：%+v", mixed.Report.Records[0])
	}
	if mixed.Report.CNAME == nil || len(*mixed.Report.CNAME) != 1 || (*mixed.Report.CNAME)[0] != "dnsx-stub.test." {
		t.Fatalf("链：%+v", mixed.Report.CNAME)
	}
}

func TestWireUDPThenOneTCP(t *testing.T) {
	for _, tc := range []struct {
		name      string
		truncated bool
		answer    bool
		rcode     int
		exit      int
		code      string
	}{
		{"完整记录", false, true, dns.RcodeSuccess, ExitOK, ""},
		{"无记录", false, false, dns.RcodeSuccess, ExitNo, CodeNoRecords},
		{"NXDOMAIN", false, false, dns.RcodeNameError, ExitNotFound, CodeNotFound},
		{"SERVFAIL", false, false, dns.RcodeServerFailure, ExitNo, CodeLookupFailed},
		{"截断且有记录", true, true, dns.RcodeSuccess, ExitNo, CodeLookupFailed},
		{"截断且无记录", true, false, dns.RcodeSuccess, ExitNo, CodeLookupFailed},
		{"截断且标为NXDOMAIN", true, false, dns.RcodeNameError, ExitNo, CodeLookupFailed},
	} {
		t.Run(tc.name, func(t *testing.T) {
			var udpN, tcpN atomic.Int32
			addr, stop, err := dnstest.ListenBoth(func(w dns.ResponseWriter, r *dns.Msg) {
				m := new(dns.Msg).SetReply(r)
				if writerNet(w) == "udp" {
					udpN.Add(1)
					m.Truncated = true
				} else {
					tcpN.Add(1)
					m.Truncated = tc.truncated
					m.Rcode = tc.rcode
					if tc.answer {
						m.Answer = []dns.RR{&dns.A{
							Hdr: dns.RR_Header{Name: r.Question[0].Name, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 7},
							A:   net.ParseIP("192.0.2.50").To4(),
						}}
					}
				}
				_ = w.WriteMsg(m)
			})
			if err != nil {
				t.Fatal(err)
			}
			t.Cleanup(stop)
			out := Lookup(context.Background(), Options{
				Name: "tc.dnsx-stub.test", Types: []string{"A"}, Timeout: 2 * time.Second, Server: addr, ShowTTL: true,
			})
			if udpN.Load() != 1 || tcpN.Load() != 1 {
				t.Fatalf("应 UDP 一次、TCP 一次：udp=%d tcp=%d", udpN.Load(), tcpN.Load())
			}
			records := out.Report.Records
			if tc.exit == ExitOK {
				if out.ExitCode != ExitOK || out.Err != nil || len(records) != 1 || records[0].Value != "192.0.2.50" ||
					records[0].TTL == nil || *records[0].TTL != 7 {
					t.Fatalf("应采用完整 TCP 答案及 TTL：exit=%d err=%+v records=%+v", out.ExitCode, out.Err, records)
				}
			} else if out.ExitCode != tc.exit || out.Err == nil || out.Err.Code != tc.code || len(records) != 0 {
				t.Fatalf("期望 %d/%s 且无记录，得到 exit=%d err=%+v records=%+v", tc.exit, tc.code, out.ExitCode, out.Err, records)
			}
		})
	}
}

func TestWireTCPFallbackSharesDeadline(t *testing.T) {
	var udpN, tcpN atomic.Int32
	addr, stop, err := dnstest.ListenBoth(func(w dns.ResponseWriter, r *dns.Msg) {
		m := new(dns.Msg).SetReply(r)
		if writerNet(w) == "udp" {
			udpN.Add(1)
			m.Truncated = true
		} else {
			tcpN.Add(1)
		}
		// 每次等待都短于预算，两次合计超时。若 TCP 重置预算，将得到 NODATA。
		time.Sleep(350 * time.Millisecond)
		_ = w.WriteMsg(m)
	})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)
	out := Lookup(context.Background(), Options{
		Name: "tc.dnsx-stub.test", Types: []string{"A"}, Timeout: 550 * time.Millisecond, Server: addr,
	})
	if udpN.Load() != 1 || tcpN.Load() != 1 || out.ExitCode != ExitTimeout || out.Err == nil ||
		out.Err.Code != CodeTimeout || len(out.Report.Records) != 0 {
		t.Fatalf("回退应耗尽同一预算：udp=%d tcp=%d exit=%d err=%+v", udpN.Load(), tcpN.Load(), out.ExitCode, out.Err)
	}
}

func TestWireTimeoutUsesRemainingBudget(t *testing.T) {
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		time.Sleep(2500 * time.Millisecond)
		m := new(dns.Msg)
		m.SetReply(r)
		if len(r.Question) > 0 && r.Question[0].Qtype == dns.TypeA {
			m.Answer = append(m.Answer, &dns.A{
				Hdr: dns.RR_Header{Name: "slow-ok.dnsx-stub.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 1},
				A:   net.ParseIP("192.0.2.40").To4(),
			})
		}
		_ = w.WriteMsg(m)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	single := Lookup(context.Background(), Options{
		Name: "slow-ok.dnsx-stub.test", Types: []string{"A"}, Timeout: 4 * time.Second, Server: addr,
	})
	if single.ExitCode != ExitOK || len(single.Report.Records) != 1 {
		t.Fatalf("4s 墙钟内 2.5s 应答应成功：%+v", single)
	}

	cmp := Lookup(context.Background(), Options{
		Name: "slow-ok.dnsx-stub.test", Types: []string{"A"}, Timeout: 4 * time.Second, Server: addr, Compare: true,
		Lookup: func(context.Context, string, string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("192.0.2.40")}, nil
		},
	})
	if cmp.ExitCode != ExitOK || cmp.Report.Match == nil || !*cmp.Report.Match {
		t.Fatalf("比较侧应共用 4s 预算并成功：%+v", cmp)
	}
}

func TestWireRepeatDoesNotResetBudget(t *testing.T) {
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		time.Sleep(2200 * time.Millisecond)
		m := new(dns.Msg)
		m.SetReply(r)
		m.Answer = append(m.Answer, &dns.A{
			Hdr: dns.RR_Header{Name: "slow-rep.dnsx-stub.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 1},
			A:   net.ParseIP("192.0.2.41").To4(),
		})
		_ = w.WriteMsg(m)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	start := time.Now()
	out := Lookup(context.Background(), Options{
		Name: "slow-rep.dnsx-stub.test", Types: []string{"A"}, Timeout: 3500 * time.Millisecond, Server: addr, Repeat: 2,
	})
	elapsed := time.Since(start)
	if out.ExitCode != ExitTimeout || out.Err == nil || out.Err.Code != CodeTimeout {
		t.Fatalf("第二次应撞上剩余预算：%+v", out)
	}
	if len(out.Report.Attempts) < 1 || len(out.Report.Attempts[0].Records) != 1 {
		t.Fatalf("第一次应在预算内成功：%+v", out.Report.Attempts)
	}
	if elapsed > 5*time.Second {
		t.Fatalf("不得按轮重置完整预算，耗时 %s", elapsed)
	}
}

func TestWireSOAZeroAndTTLZeroSameSource(t *testing.T) {
	t.Parallel()
	out := Lookup(context.Background(), Options{
		Name: "zero.soa.test", Types: []string{"SOA"}, Timeout: time.Second, Server: "192.0.2.53:53", ShowTTL: true,
		Exchange: func(context.Context, string, string, uint16) ([]dns.RR, error) {
			return []dns.RR{&dns.SOA{
				Hdr:     dns.RR_Header{Name: "zero.soa.test.", Rrtype: dns.TypeSOA, Class: dns.ClassINET, Ttl: 0},
				Ns:      "ns.",
				Mbox:    "a.",
				Serial:  0,
				Refresh: 0,
				Retry:   0,
				Expire:  0,
				Minttl:  0,
			}}, nil
		},
	})
	if out.ExitCode != ExitOK || len(out.Report.Records) != 1 {
		t.Fatalf("零值 SOA 应成功：%+v", out)
	}
	rec := out.Report.Records[0]
	if rec.Value != "ns. a. 0 0 0 0 0" || rec.TTL == nil || *rec.TTL != 0 {
		t.Fatalf("value/ttl：%+v", rec)
	}
	if rec.Serial == nil || *rec.Serial != 0 || rec.Minimum == nil || *rec.Minimum != 0 {
		t.Fatalf("数值字段：%+v", rec)
	}
	raw, err := json.Marshal(out.Report)
	if err != nil {
		t.Fatal(err)
	}
	s := string(raw)
	for _, key := range []string{`"ttl":0`, `"serial":0`, `"refresh":0`, `"retry":0`, `"expire":0`, `"minimum":0`} {
		if !strings.Contains(s, key) {
			t.Fatalf("JSON 不得丢掉 %s：%s", key, s)
		}
	}
}

func longCNAMEAnswer() []dns.RR {
	rrs := make([]dns.RR, 0, 18)
	for i := 0; i < 17; i++ {
		rrs = append(rrs, &dns.CNAME{
			Hdr:    dns.RR_Header{Name: "alias.long.test.", Rrtype: dns.TypeCNAME, Class: dns.ClassINET, Ttl: 1},
			Target: fmt.Sprintf("h%02d.long.test.", i),
		})
	}
	rrs = append(rrs, &dns.A{
		Hdr: dns.RR_Header{Name: "h16.long.test.", Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: 1},
		A:   net.ParseIP("192.0.2.16").To4(),
	})
	return rrs
}

func loopCNAMEAnswer() []dns.RR {
	return []dns.RR{
		&dns.CNAME{Hdr: dns.RR_Header{Name: "a.loop.test.", Rrtype: dns.TypeCNAME, Class: dns.ClassINET}, Target: "b.loop.test."},
		&dns.CNAME{Hdr: dns.RR_Header{Name: "b.loop.test.", Rrtype: dns.TypeCNAME, Class: dns.ClassINET}, Target: "a.loop.test."},
		&dns.CNAME{Hdr: dns.RR_Header{Name: "a.loop.test.", Rrtype: dns.TypeCNAME, Class: dns.ClassINET}, Target: "b.loop.test."},
		&dns.A{Hdr: dns.RR_Header{Name: "b.loop.test.", Rrtype: dns.TypeA, Class: dns.ClassINET}, A: net.ParseIP("192.0.2.2").To4()},
	}
}

func TestWireCNAMEOrderLoopAndCap(t *testing.T) {
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		m := new(dns.Msg)
		m.SetReply(r)
		if len(r.Question) == 0 {
			_ = w.WriteMsg(m)
			return
		}
		switch dns.Fqdn(r.Question[0].Name) {
		case "alias.long.test.":
			if r.Question[0].Qtype == dns.TypeA {
				m.Answer = longCNAMEAnswer()
			}
		case "a.loop.test.":
			if r.Question[0].Qtype == dns.TypeA {
				m.Answer = loopCNAMEAnswer()
			}
		}
		if writerNet(w) == "udp" && len(m.Answer) > 1 {
			m.Truncate(dns.MinMsgSize)
		}
		_ = w.WriteMsg(m)
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	long := Lookup(context.Background(), Options{
		Name: "alias.long.test", Types: []string{"A"}, Timeout: time.Second, Server: addr, ShowCNAME: true,
	})
	if long.ExitCode != ExitOK || long.Report.CNAME == nil || len(*long.Report.CNAME) != maxCNAMEHops {
		t.Fatalf("最多 16 跳：exit=%d err=%v recs=%+v cname=%+v", long.ExitCode, long.Err, long.Report.Records, long.Report.CNAME)
	}
	if (*long.Report.CNAME)[0] != "h00.long.test." || (*long.Report.CNAME)[15] != "h15.long.test." {
		t.Fatalf("顺序：%v", *long.Report.CNAME)
	}
	loopOut := Lookup(context.Background(), Options{
		Name: "a.loop.test", Types: []string{"A"}, Timeout: time.Second, Server: addr, ShowCNAME: true,
	})
	if loopOut.Report.CNAME == nil || len(*loopOut.Report.CNAME) != 2 || (*loopOut.Report.CNAME)[0] != "b.loop.test." || (*loopOut.Report.CNAME)[1] != "a.loop.test." {
		t.Fatalf("目标重复即停：%+v", loopOut.Report.CNAME)
	}
}

func TestWireCancelAbortsOwnedUDPRead(t *testing.T) {
	seen := make(chan struct{}, 1)
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		if len(r.Question) == 0 || !strings.Contains(r.Question[0].Name, "hold.") {
			dnstest.Handler(w, r)
			return
		}
		select {
		case seen <- struct{}{}:
		default:
		}
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan Outcome, 1)
	start := time.Now()
	go func() {
		done <- Lookup(ctx, Options{
			Name: "hold.dnsx-stub.test", Types: []string{"A"}, Timeout: 3 * time.Second, Server: addr,
		})
	}()
	select {
	case <-seen:
	case <-time.After(2 * time.Second):
		t.Fatal("未看到静默 UDP 查询")
	}
	cancel()
	var out Outcome
	select {
	case out = <-done:
	case <-time.After(2 * time.Second):
		t.Fatal("取消后 UDP 读未返回")
	}
	if time.Since(start) >= 2500*time.Millisecond {
		t.Fatalf("取消不得等满超时，耗时 %s", time.Since(start))
	}
	if out.ExitCode != ExitInterrupted {
		t.Fatalf("应中断而非超时：%+v", out)
	}
	again := Lookup(context.Background(), Options{
		Name: "dnsx-stub.test", Types: []string{"A"}, Timeout: time.Second, Server: addr,
	})
	if again.ExitCode != ExitOK || len(again.Report.Records) != 1 {
		t.Fatalf("取消只应关掉本次连接：%+v", again)
	}
}

func TestWireCancelAbortsOwnedTCPRead(t *testing.T) {
	var udpN, tcpN atomic.Int32
	seenTCP := make(chan struct{}, 1)
	var answer atomic.Bool
	h := func(w dns.ResponseWriter, r *dns.Msg) {
		if answer.Load() {
			dnstest.Handler(w, r)
			return
		}
		m := new(dns.Msg)
		m.SetReply(r)
		if writerNet(w) == "udp" {
			udpN.Add(1)
			m.Truncated = true
			_ = w.WriteMsg(m)
			return
		}
		tcpN.Add(1)
		select {
		case seenTCP <- struct{}{}:
		default:
		}
	}
	addr, stop, err := dnstest.ListenBoth(h)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(stop)

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan Outcome, 1)
	start := time.Now()
	go func() {
		done <- Lookup(ctx, Options{
			Name: "hold.dnsx-stub.test", Types: []string{"A"}, Timeout: 3 * time.Second, Server: addr,
		})
	}()
	select {
	case <-seenTCP:
	case <-time.After(2 * time.Second):
		t.Fatal("未看到静默 TCP 查询")
	}
	cancel()
	var out Outcome
	select {
	case out = <-done:
	case <-time.After(2 * time.Second):
		t.Fatal("取消后 TCP 读未返回")
	}
	if time.Since(start) >= 2500*time.Millisecond {
		t.Fatalf("取消不得等满超时，耗时 %s", time.Since(start))
	}
	if out.ExitCode != ExitInterrupted {
		t.Fatalf("应中断而非超时：%+v", out)
	}
	if udpN.Load() != 1 || tcpN.Load() != 1 {
		t.Fatalf("应先 UDP 再停在本次 TCP：udp=%d tcp=%d", udpN.Load(), tcpN.Load())
	}
	answer.Store(true)
	again := Lookup(context.Background(), Options{
		Name: "dnsx-stub.test", Types: []string{"A"}, Timeout: time.Second, Server: addr,
	})
	if again.ExitCode != ExitOK || len(again.Report.Records) != 1 {
		t.Fatalf("取消只应关掉本次连接：%+v", again)
	}
}
