// Package dnstest 提供本机可控 DNS 应答桩。网络是 I/O，测试与 smoke 禁止依赖公网。
package dnstest

import (
	"fmt"
	"net"
	"testing"
	"time"

	"github.com/miekg/dns"
)

const (
	// StubName 是桩上的成功夹具名（RFC 2606 .test）。
	StubName = "dnsx-stub.test."
	// NXName 是桩上的 NXDOMAIN 夹具名。
	NXName = "nx.dnsx-stub.test."
	// NodataName 是桩上的 NODATA 夹具名。
	NodataName = "nodata.dnsx-stub.test."
	// SlowName 是桩上延迟应答的夹具名（用于超时）。
	SlowName = "slow.dnsx-stub.test."
	// DelayName 是人为延迟后再按成功夹具回答 A 的名字，供 --jobs 耗时对比。
	DelayName = "delay.dnsx-stub.test."
	// StubDelay 是 DelayName 写出应答前的等待。测试只断言并发明显短于串行。
	StubDelay = 200 * time.Millisecond
	// AliasName 是 1 跳 CNAME 夹具（CNAME → StubName）。
	AliasName = "alias.dnsx-stub.test."
	// StubTTL 是夹具 RR 的已知 TTL 秒（--ttl 契约用，不是缓存百科）。
	StubTTL = 300
	// PtrIPv4Target 是 127.0.0.1 反向夹具的 PTR 目标。
	PtrIPv4Target = "localhost."
	// PtrIPv6Target 是 2001:db8::1 反向夹具的 PTR 目标。
	PtrIPv6Target = "dnsx-stub.test."
	// StubSOA* 是 dnsx-stub.test. 的已知 SOA 权威字段。
	StubSOAMname   = "ns.dnsx-stub.test."
	StubSOARname   = "hostmaster.dnsx-stub.test."
	StubSOASerial  = uint32(2026010101)
	StubSOARefresh = uint32(3600)
	StubSOARetry   = uint32(600)
	StubSOAExpire  = uint32(86400)
	StubSOAMinimum = uint32(300)
	// StubSOAValue 是同源规范 RDATA 一行。
	StubSOAValue = "ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300"
)

// AValue / AAAAValue 是成功夹具的地址（TEST-NET-1 / 文档用 IPv6）。
var (
	AValue    = net.ParseIP("192.0.2.1").To4()
	AAAAValue = net.ParseIP("2001:db8::1")
	// PtrIPv4Arpa / PtrIPv6Arpa 是反向夹具 QNAME（含尾点）。
	PtrIPv4Arpa string
	PtrIPv6Arpa string
)

func init() {
	PtrIPv4Arpa, _ = dns.ReverseAddr("127.0.0.1")
	PtrIPv6Arpa, _ = dns.ReverseAddr(AAAAValue.String())
}

// Handler 按 RFC 1035 回答 dnsx-stub.test 夹具。
func Handler(w dns.ResponseWriter, r *dns.Msg) {
	m := new(dns.Msg)
	m.SetReply(r)
	if len(r.Question) == 0 {
		_ = w.WriteMsg(m)
		return
	}
	q := r.Question[0]
	name := dns.Fqdn(q.Name)
	switch name {
	case StubName:
		switch q.Qtype {
		case dns.TypeA:
			m.Answer = append(m.Answer, &dns.A{
				Hdr: dns.RR_Header{Name: StubName, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: StubTTL},
				A:   AValue,
			})
		case dns.TypeAAAA:
			m.Answer = append(m.Answer, &dns.AAAA{
				Hdr:  dns.RR_Header{Name: StubName, Rrtype: dns.TypeAAAA, Class: dns.ClassINET, Ttl: StubTTL},
				AAAA: AAAAValue,
			})
		case dns.TypeMX:
			m.Answer = append(m.Answer, &dns.MX{
				Hdr:        dns.RR_Header{Name: StubName, Rrtype: dns.TypeMX, Class: dns.ClassINET, Ttl: StubTTL},
				Preference: 10,
				Mx:         "mail.dnsx-stub.test.",
			})
		case dns.TypeTXT:
			m.Answer = append(m.Answer, &dns.TXT{
				Hdr: dns.RR_Header{Name: StubName, Rrtype: dns.TypeTXT, Class: dns.ClassINET, Ttl: StubTTL},
				Txt: []string{"dnsx-stub"},
			})
		case dns.TypeNS:
			m.Answer = append(m.Answer, &dns.NS{
				Hdr: dns.RR_Header{Name: StubName, Rrtype: dns.TypeNS, Class: dns.ClassINET, Ttl: StubTTL},
				Ns:  "ns.dnsx-stub.test.",
			})
		case dns.TypeSOA:
			m.Answer = append(m.Answer, &dns.SOA{
				Hdr:     dns.RR_Header{Name: StubName, Rrtype: dns.TypeSOA, Class: dns.ClassINET, Ttl: StubTTL},
				Ns:      StubSOAMname,
				Mbox:    StubSOARname,
				Serial:  StubSOASerial,
				Refresh: StubSOARefresh,
				Retry:   StubSOARetry,
				Expire:  StubSOAExpire,
				Minttl:  StubSOAMinimum,
			})
		default:
			// NOERROR / NODATA
		}
	case AliasName:
		cname := &dns.CNAME{
			Hdr:    dns.RR_Header{Name: AliasName, Rrtype: dns.TypeCNAME, Class: dns.ClassINET, Ttl: StubTTL},
			Target: StubName,
		}
		switch q.Qtype {
		case dns.TypeA:
			m.Answer = append(m.Answer, cname, &dns.A{
				Hdr: dns.RR_Header{Name: StubName, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: StubTTL},
				A:   AValue,
			})
		case dns.TypeAAAA:
			m.Answer = append(m.Answer, cname, &dns.AAAA{
				Hdr:  dns.RR_Header{Name: StubName, Rrtype: dns.TypeAAAA, Class: dns.ClassINET, Ttl: StubTTL},
				AAAA: AAAAValue,
			})
		case dns.TypeCNAME:
			m.Answer = append(m.Answer, cname)
		default:
			// NOERROR / NODATA
		}
	case NXName:
		m.Rcode = dns.RcodeNameError
	case NodataName:
		// NOERROR 空 Answer
	case SlowName:
		return
	case DelayName:
		time.Sleep(StubDelay)
		if q.Qtype == dns.TypeA {
			m.Answer = append(m.Answer, &dns.A{
				Hdr: dns.RR_Header{Name: DelayName, Rrtype: dns.TypeA, Class: dns.ClassINET, Ttl: StubTTL},
				A:   AValue,
			})
		}
	case dns.Fqdn(PtrIPv4Arpa):
		if q.Qtype == dns.TypePTR {
			m.Answer = append(m.Answer, &dns.PTR{
				Hdr: dns.RR_Header{Name: PtrIPv4Arpa, Rrtype: dns.TypePTR, Class: dns.ClassINET, Ttl: StubTTL},
				Ptr: PtrIPv4Target,
			})
		}
	case dns.Fqdn(PtrIPv6Arpa):
		if q.Qtype == dns.TypePTR {
			m.Answer = append(m.Answer, &dns.PTR{
				Hdr: dns.RR_Header{Name: PtrIPv6Arpa, Rrtype: dns.TypePTR, Class: dns.ClassINET, Ttl: StubTTL},
				Ptr: PtrIPv6Target,
			})
		}
	default:
		m.Rcode = dns.RcodeNameError
	}
	_ = w.WriteMsg(m)
}

// ListenBoth 在 127.0.0.1 的同一端口同时听 UDP 与 TCP。调用方负责 stop。
func ListenBoth(h dns.HandlerFunc) (addr string, stop func(), err error) {
	if h == nil {
		h = Handler
	}
	ln, pc, err := listenBothSockets(net.Listen, net.ListenPacket)
	if err != nil {
		return "", nil, err
	}
	udpSrv := &dns.Server{PacketConn: pc, Handler: h, ReadTimeout: 8 * time.Second, WriteTimeout: 8 * time.Second}
	tcpSrv := &dns.Server{Listener: ln, Handler: h, ReadTimeout: 8 * time.Second, WriteTimeout: 8 * time.Second}
	udpDone := make(chan struct{})
	tcpDone := make(chan struct{})
	go func() {
		defer close(udpDone)
		_ = udpSrv.ActivateAndServe()
	}()
	go func() {
		defer close(tcpDone)
		_ = tcpSrv.ActivateAndServe()
	}()
	stop = func() {
		_ = udpSrv.Shutdown()
		_ = tcpSrv.Shutdown()
		<-udpDone
		<-tcpDone
	}
	return pc.LocalAddr().String(), stop, nil
}

// listenBothSockets 为本地测试桩取得同端口双协议监听；TCP和UDP端口占用互不保证。
// 先由系统分配TCP端口，UDP冲突则关闭本次监听并有界重选，不放宽任何产品断言。
func listenBothSockets(listen func(string, string) (net.Listener, error), packet func(string, string) (net.PacketConn, error)) (net.Listener, net.PacketConn, error) {
	var lastErr error
	for attempt := 0; attempt < 32; attempt++ {
		ln, err := listen("tcp", "127.0.0.1:0")
		if err != nil {
			return nil, nil, err
		}
		pc, err := packet("udp", ln.Addr().String())
		if err == nil {
			return ln, pc, nil
		}
		_ = ln.Close()
		lastErr = err
	}
	return nil, nil, fmt.Errorf("本地DNS测试桩无法取得同端口TCP/UDP监听：%w", lastErr)
}

// Listen 在 127.0.0.1 的随机 UDP 端口启动桩。调用方负责 stop。
func Listen(h dns.HandlerFunc) (addr string, stop func(), err error) {
	if h == nil {
		h = Handler
	}
	pc, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		return "", nil, err
	}
	udpAddr, ok := pc.LocalAddr().(*net.UDPAddr)
	if !ok {
		_ = pc.Close()
		return "", nil, fmt.Errorf("非 UDP 地址：%v", pc.LocalAddr())
	}
	srv := &dns.Server{PacketConn: pc, Handler: h, ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second}
	done := make(chan struct{})
	go func() {
		defer close(done)
		_ = srv.ActivateAndServe()
	}()
	stop = func() {
		_ = srv.Shutdown()
		<-done
	}
	return udpAddr.String(), stop, nil
}

// Start 给测试用：启动夹具桩并在 Cleanup 时关闭。
func Start(tb testing.TB) string {
	tb.Helper()
	addr, stop, err := Listen(Handler)
	if err != nil {
		tb.Fatalf("启动 DNS 桩失败：%v", err)
	}
	tb.Cleanup(stop)
	return addr
}
