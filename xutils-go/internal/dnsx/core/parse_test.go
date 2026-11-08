package core

import (
	"net"
	"strings"
	"testing"
	"time"

	"github.com/miekg/dns"
)

func TestParseDuration(t *testing.T) {
	t.Parallel()
	d, err := ParseDuration("--timeout", "5s")
	if err != nil || d != 5*time.Second {
		t.Fatalf("5s → %v %v", d, err)
	}
	d, err = ParseDuration("--timeout", "500ms")
	if err != nil || d != 500*time.Millisecond {
		t.Fatalf("500ms → %v %v", d, err)
	}
	if _, err = ParseDuration("--timeout", "notaduration"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("非法 duration 应 invalid_input，得到 %v", err)
	}
	d, err = ParseDuration("--timeout", "-1s")
	if err != nil || d != -time.Second {
		t.Fatalf("负值应能解析，由 CLI 判用法错误：%v %v", d, err)
	}
}

func TestParseName(t *testing.T) {
	t.Parallel()
	got, err := ParseName("  localhost.  ")
	if err != nil || got != "localhost." {
		t.Fatalf("trim FQDN：%q %v", got, err)
	}
	if _, err = ParseName(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("空名应失败")
	}
	if _, err = ParseName("   "); err == nil {
		t.Fatal("空白应失败")
	}
	if _, err = ParseName("foo bar"); err == nil {
		t.Fatal("含空白应失败")
	}
	if _, err = ParseName("bad\u00a0name"); err == nil || !strings.Contains(err.Message, "空白") {
		t.Fatal("内部 NBSP 应失败")
	}
	if _, err = ParseName("bad\vname"); err == nil {
		t.Fatal("内部 VT 应失败")
	}
	if _, err = ParseName("bad\fname"); err == nil {
		t.Fatal("内部 FF 应失败")
	}
	if _, err = ParseName("\u00a0"); err == nil || err.Message != "主机名为空" {
		t.Fatalf("仅 NBSP 应为空名：%v", err)
	}
	got, err = ParseName("\vok.test\f")
	if err != nil || got != "ok.test" {
		t.Fatalf("首尾 VT/FF 应 trim：%q %v", got, err)
	}
	got, err = ParseName("\u00a0ok.test\u00a0")
	if err != nil || got != "ok.test" {
		t.Fatalf("首尾 NBSP 应 trim：%q %v", got, err)
	}
	got, err = ParseName("OK.TEST")
	if err != nil || got != "OK.TEST" {
		t.Fatalf("不得顺带折叠大小写：%q %v", got, err)
	}
	if _, err = ParseName("http://example.com"); err == nil {
		t.Fatal("URL 应失败")
	}
	got, err = ParseName("127.0.0.1")
	if err != nil || got != "127.0.0.1" {
		t.Fatalf("IPv4 字面量：%q %v", got, err)
	}
	got, err = ParseName("::1")
	if err != nil || got != "::1" {
		t.Fatalf("IPv6 字面量：%q %v", got, err)
	}
}

func TestParseTypes(t *testing.T) {
	t.Parallel()
	got, err := ParseTypes("A")
	if err != nil || len(got) != 1 || got[0] != "A" {
		t.Fatalf("A → %v %v", got, err)
	}
	got, err = ParseTypes("aaaa")
	if err != nil || len(got) != 1 || got[0] != "AAAA" {
		t.Fatalf("aaaa → %v %v", got, err)
	}
	got, err = ParseTypes("AAAA,A")
	if err != nil || len(got) != 2 || got[0] != "A" || got[1] != "AAAA" {
		t.Fatalf("稳定序：%v %v", got, err)
	}
	got, err = ParseTypes("A,A,AAAA")
	if err != nil || len(got) != 2 {
		t.Fatalf("去重：%v %v", got, err)
	}
	got, err = ParseTypes("mx")
	if err != nil || len(got) != 1 || got[0] != "MX" {
		t.Fatalf("mx → %v %v", got, err)
	}
	got, err = ParseTypes("TXT")
	if err != nil || len(got) != 1 || got[0] != "TXT" {
		t.Fatalf("TXT → %v %v", got, err)
	}
	got, err = ParseTypes("NS,ns")
	if err != nil || len(got) != 1 || got[0] != "NS" {
		t.Fatalf("NS 去重：%v %v", got, err)
	}
	got, err = ParseTypes("cname")
	if err != nil || len(got) != 1 || got[0] != "CNAME" {
		t.Fatalf("cname → %v %v", got, err)
	}
	got, err = ParseTypes("ptr")
	if err != nil || len(got) != 1 || got[0] != "PTR" {
		t.Fatalf("ptr → %v %v", got, err)
	}
	got, err = ParseTypes("soa")
	if err != nil || len(got) != 1 || got[0] != "SOA" {
		t.Fatalf("soa → %v %v", got, err)
	}
	if _, err = ParseTypes(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("空 type 应失败")
	}
	if _, err = ParseTypes("ANY"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("ANY 应失败")
	}
	if _, err = ParseTypes("A,MX"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,MX 应失败")
	}
	if _, err = ParseTypes("A,CNAME"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,CNAME 应失败")
	}
	if _, err = ParseTypes("A,PTR"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,PTR 应失败")
	}
	if _, err = ParseTypes("A,SOA"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,SOA 应失败")
	}
	if _, err = ParseTypes("MX,TXT"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("MX,TXT 应失败")
	}
	if _, err = ParseTypes("CNAME,MX"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("CNAME,MX 应失败")
	}
	if _, err = ParseTypes("PTR,NS"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("PTR,NS 应失败")
	}
	if _, err = ParseTypes("MX,SOA"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("MX,SOA 应失败")
	}
	if _, err = ParseTypes("A,"); err == nil {
		t.Fatal("空段应失败")
	}
}

func TestNetworkFor(t *testing.T) {
	t.Parallel()
	if NetworkFor([]string{"A", "AAAA"}) != "ip" {
		t.Fatal("双栈应为 ip")
	}
	if NetworkFor([]string{"A"}) != "ip4" {
		t.Fatal("仅 A 应为 ip4")
	}
	if NetworkFor([]string{"AAAA"}) != "ip6" {
		t.Fatal("仅 AAAA 应为 ip6")
	}
}

func TestLookupKind(t *testing.T) {
	t.Parallel()
	if LookupKind([]string{"A", "AAAA"}) != "ip" {
		t.Fatal("双栈")
	}
	if LookupKind([]string{"MX"}) != "mx" {
		t.Fatal("mx")
	}
	if LookupKind([]string{"TXT"}) != "txt" {
		t.Fatal("txt")
	}
	if LookupKind([]string{"NS"}) != "ns" {
		t.Fatal("ns")
	}
	if LookupKind([]string{"CNAME"}) != "cname" {
		t.Fatal("cname")
	}
	if LookupKind([]string{"PTR"}) != "ptr" {
		t.Fatal("ptr")
	}
	if LookupKind([]string{"SOA"}) != "soa" {
		t.Fatal("soa")
	}
}

func TestParseServer(t *testing.T) {
	t.Parallel()
	got, err := ParseServer("127.0.0.1")
	if err != nil || got != "127.0.0.1:53" {
		t.Fatalf("默认端口 53：%q %v", got, err)
	}
	got, err = ParseServer("127.0.0.1:5353")
	if err != nil || got != "127.0.0.1:5353" {
		t.Fatalf("显式端口：%q %v", got, err)
	}
	got, err = ParseServer("::1")
	if err != nil || got != "[::1]:53" {
		t.Fatalf("IPv6 默认端口：%q %v", got, err)
	}
	got, err = ParseServer("[::1]:5353")
	if err != nil || got != "[::1]:5353" {
		t.Fatalf("IPv6 显式端口：%q %v", got, err)
	}
	got, err = ParseServer("localhost")
	if err != nil || got != "localhost:53" {
		t.Fatalf("主机名：%q %v", got, err)
	}
	if _, err = ParseServer(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("空 server 应失败")
	}
	if _, err = ParseServer("  "); err == nil {
		t.Fatal("空白应失败")
	}
	if _, err = ParseServer("bad server"); err == nil {
		t.Fatal("含空白应失败")
	}
	if _, err = ParseServer("udp://127.0.0.1"); err == nil {
		t.Fatal("URL 应失败")
	}
	if _, err = ParseServer("127.0.0.1:0"); err == nil {
		t.Fatal("端口 0 应失败")
	}
	if _, err = ParseServer("127.0.0.1:65536"); err == nil {
		t.Fatal("端口过大应失败")
	}
	if _, err = ParseServer("::1:99999"); err == nil {
		t.Fatal("非法 IPv6:port 应失败")
	}
}

func TestParseRepeat(t *testing.T) {
	t.Parallel()
	n, err := ParseRepeat("2")
	if err != nil || n != 2 {
		t.Fatalf("2 → %d %v", n, err)
	}
	n, err = ParseRepeat(" 10 ")
	if err != nil || n != 10 {
		t.Fatalf("10 → %d %v", n, err)
	}
	if _, err = ParseRepeat(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空串应 invalid_input，得到 %v", err)
	}
	if _, err = ParseRepeat("1"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("1 应非法，得到 %v", err)
	}
	if _, err = ParseRepeat("0"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("0 应非法，得到 %v", err)
	}
	if _, err = ParseRepeat("-3"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("负数应非法，得到 %v", err)
	}
	if _, err = ParseRepeat("2.5"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("非整数应非法，得到 %v", err)
	}
	if _, err = ParseRepeat("abc"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("字母应非法，得到 %v", err)
	}
}

func TestPtrQueryNameAndArpaToIP(t *testing.T) {
	t.Parallel()
	v4, err := dns.ReverseAddr("127.0.0.1")
	if err != nil {
		t.Fatal(err)
	}
	if got := PtrQueryName("127.0.0.1"); got != v4 {
		t.Fatalf("IPv4 → arpa：%q want %q", got, v4)
	}
	v6, err := dns.ReverseAddr("::1")
	if err != nil {
		t.Fatal(err)
	}
	if got := PtrQueryName("::1"); got != v6 {
		t.Fatalf("IPv6 → arpa：%q want %q", got, v6)
	}
	if got := PtrQueryName("1.0.0.127.in-addr.arpa"); got != "1.0.0.127.in-addr.arpa" {
		t.Fatalf("已是 arpa 应原样：%q", got)
	}
	if got := PtrQueryName("1.0.0.127.in-addr.arpa."); got != "1.0.0.127.in-addr.arpa." {
		t.Fatalf("已是 arpa 尾点应原样：%q", got)
	}
	if ip := ArpaToIP("1.0.0.127.in-addr.arpa"); ip == nil || !ip.Equal(net.ParseIP("127.0.0.1")) {
		t.Fatalf("arpa → IPv4：%v", ip)
	}
	if ip := ArpaToIP("1.0.0.127.IN-ADDR.ARPA."); ip == nil || !ip.Equal(net.ParseIP("127.0.0.1")) {
		t.Fatalf("大小写/尾点 arpa → IPv4：%v", ip)
	}
	if ip := ArpaToIP(v6); ip == nil || !ip.Equal(net.ParseIP("::1")) {
		t.Fatalf("arpa → IPv6：%v", ip)
	}
	db8, err := dns.ReverseAddr("2001:db8::1")
	if err != nil {
		t.Fatal(err)
	}
	if ip := ArpaToIP(db8); ip == nil || !ip.Equal(net.ParseIP("2001:db8::1")) {
		t.Fatalf("文档 IPv6 arpa → IP：%v want 2001:db8::1", ip)
	}
	if ArpaToIP("localhost") != nil {
		t.Fatal("普通名不得还原为 IP")
	}
	if PtrLookupAddr("127.0.0.1") != "127.0.0.1" {
		t.Fatalf("IPv4 LookupAddr：%q", PtrLookupAddr("127.0.0.1"))
	}
	if PtrLookupAddr("1.0.0.127.in-addr.arpa.") != "127.0.0.1" {
		t.Fatalf("arpa LookupAddr：%q", PtrLookupAddr("1.0.0.127.in-addr.arpa."))
	}
}

func TestParseJobs(t *testing.T) {
	t.Parallel()
	for _, raw := range []string{"1", "64", "04", " 8 "} {
		n, err := ParseJobs(raw)
		if err != nil {
			t.Fatalf("%q → %v", raw, err)
		}
		if raw == "1" && n != 1 || raw == "64" && n != 64 || raw == "04" && n != 4 || raw == " 8 " && n != 8 {
			t.Fatalf("%q → %d", raw, n)
		}
	}
	for _, raw := range []string{"", "0", "65", "abc", "-3", "1.5", "+"} {
		if _, err := ParseJobs(raw); err == nil || err.Code != CodeInvalidInput {
			t.Fatalf("%q 应 invalid_input，得到 %v", raw, err)
		}
	}
}
