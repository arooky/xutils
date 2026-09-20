package core

import (
	"testing"
	"time"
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
	if _, err = ParseTypes(""); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("空 type 应失败")
	}
	if _, err = ParseTypes("SOA"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("SOA 应失败")
	}
	if _, err = ParseTypes("A,MX"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,MX 应失败")
	}
	if _, err = ParseTypes("A,CNAME"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("A,CNAME 应失败")
	}
	if _, err = ParseTypes("MX,TXT"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("MX,TXT 应失败")
	}
	if _, err = ParseTypes("CNAME,MX"); err == nil || err.Code != CodeInvalidInput {
		t.Fatal("CNAME,MX 应失败")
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
