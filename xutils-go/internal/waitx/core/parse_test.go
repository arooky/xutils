package core

import (
	"context"
	"net/http"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestParseKind(t *testing.T) {
	t.Parallel()
	cases := []struct {
		in     string
		want   Kind
		wantOK bool
	}{
		{"file", KindFile, true},
		{"FILE", KindFile, true},
		{" Tcp ", KindTCP, true},
		{"HTTP", KindHTTP, true},
		{"pid", KindPid, true},
		{"PID", KindPid, true},
		{"unix", KindUnix, true},
		{"UNIX", KindUnix, true},
		{"name", KindName, true},
		{"NAME", KindName, true},
		{"udp", KindUDP, true},
		{"UDP", KindUDP, true},
		{"port", "", false},
		{"", "", false},
	}
	for _, c := range cases {
		got, ok := ParseKind(c.in)
		if ok != c.wantOK || got != c.want {
			t.Errorf("ParseKind(%q)=(%q,%v) 期望 (%q,%v)", c.in, got, ok, c.want, c.wantOK)
		}
	}
}

func TestParseDuration(t *testing.T) {
	t.Parallel()
	d, err := ParseDuration("--timeout", "30s")
	if err != nil || d != 30*time.Second {
		t.Fatalf("30s → %v %v", d, err)
	}
	d, err = ParseDuration("--interval", "500ms")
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

func TestParseTCPTarget(t *testing.T) {
	t.Parallel()
	h, p, err := ParseTCPTarget("127.0.0.1:1")
	if err != nil || h != "127.0.0.1" || p != 1 {
		t.Fatalf("got %s %d %v", h, p, err)
	}
	h, p, err = ParseTCPTarget("[::1]:8080")
	if err != nil || h != "::1" || p != 8080 {
		t.Fatalf("ipv6 got %s %d %v", h, p, err)
	}
	if _, _, err = ParseTCPTarget("localhost"); err == nil {
		t.Fatal("缺端口应失败")
	}
	if _, _, err = ParseTCPTarget("localhost:99999"); err == nil {
		t.Fatal("端口越界应失败")
	}
	if _, _, err = ParseTCPTarget(":80"); err == nil {
		t.Fatal("空主机应失败")
	}
}

func TestParseUDPTarget(t *testing.T) {
	t.Parallel()
	got, err := ParseUDPTarget([]string{"127.0.0.1:1"})
	if err != nil || got != "127.0.0.1:1" {
		t.Fatalf("单参数回显原文：%q %v", got, err)
	}
	got, err = ParseUDPTarget([]string{"127.0.0.1", "1"})
	if err != nil || got != "127.0.0.1:1" {
		t.Fatalf("双参数规范化：%q %v", got, err)
	}
	got, err = ParseUDPTarget([]string{"::1", "53"})
	if err != nil || got != "[::1]:53" {
		t.Fatalf("裸 IPv6 双参数：%q %v", got, err)
	}
	got, err = ParseUDPTarget([]string{"[::1]:8080"})
	if err != nil || got != "[::1]:8080" {
		t.Fatalf("单参数 IPv6：%q %v", got, err)
	}
	if _, e := ParseUDPTarget([]string{"localhost"}); e == nil || e.Code != CodeInvalidInput {
		t.Fatal("缺端口应 invalid_input")
	}
	if _, e := ParseUDPTarget([]string{"localhost", "99999"}); e == nil || e.Code != CodeInvalidInput {
		t.Fatal("端口越界应 invalid_input")
	}
	if _, e := ParseUDPTarget([]string{":80"}); e == nil || e.Code != CodeInvalidInput {
		t.Fatal("空主机应失败")
	}
	if _, e := ParseUDPTarget(nil); e == nil || e.Code != CodeUsageError {
		t.Fatal("零参数应 usage_error")
	}
	if _, e := ParseUDPTarget([]string{"a", "1", "extra"}); e == nil || e.Code != CodeUsageError {
		t.Fatal("三参数应 usage_error")
	}
}

func TestParseHTTPTarget(t *testing.T) {
	t.Parallel()
	u, err := ParseHTTPTarget("https://example.com/health")
	if err != nil || u.Scheme != "https" {
		t.Fatalf("got %v %v", u, err)
	}
	if _, err = ParseHTTPTarget("example.com"); err == nil {
		t.Fatal("缺 scheme 应失败")
	}
	if _, err = ParseHTTPTarget("ftp://x"); err == nil {
		t.Fatal("ftp 应失败")
	}
}

func TestParsePID(t *testing.T) {
	t.Parallel()
	n, err := ParsePID("999999")
	if err != nil || n != 999999 {
		t.Fatalf("999999 → %d %v", n, err)
	}
	n, err = ParsePID(" 1 ")
	if err != nil || n != 1 {
		t.Fatalf("1 → %d %v", n, err)
	}
	n, err = ParsePID("2147483647")
	if err != nil || n != 2147483647 {
		t.Fatalf("int32 上限 → %d %v", n, err)
	}
	for input, want := range map[string]uint32{"2147483648": 2147483648, "4294967295": 4294967295} {
		got, e := ParsePID(input)
		if runtime.GOOS == "windows" {
			if e != nil || got != want {
				t.Errorf("Windows PID %s → %d %v", input, got, e)
			}
		} else if e == nil || e.Code != CodeInvalidInput || !strings.Contains(e.Message, "2147483647") {
			t.Errorf("Unix PID %s 应因越界失败，得到 %d %v", input, got, e)
		}
	}
	for _, s := range []string{"", "0", "-1", "+1", "abc", "1.5", "4294967296", "0x10"} {
		if _, e := ParsePID(s); e == nil || e.Code != CodeInvalidInput {
			t.Errorf("ParsePID(%q) 应 invalid_input，得到 %v", s, e)
		}
		r := probePid(context.Background(), s)
		if r.OK || applyInvert(Options{Invert: true}, r).OK {
			t.Errorf("非法 PID %q 的正反向探测均不应放行，得到 %+v", s, r)
		}
	}
}

func TestParseStatusList(t *testing.T) {
	t.Parallel()
	got, err := ParseStatusList("")
	if err != nil || got != nil {
		t.Fatalf("空串应 nil：%v %v", got, err)
	}
	got, err = ParseStatusList("200,204")
	if err != nil || len(got) != 2 || got[0] != 200 || got[1] != 204 {
		t.Fatalf("got %v %v", got, err)
	}
	if _, err = ParseStatusList("200,abc"); err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("非整数应 invalid_input：%v", err)
	}
}

func TestParseHTTPMethod(t *testing.T) {
	t.Parallel()
	got, err := ParseHTTPMethod("GET")
	if err != nil || got != http.MethodGet {
		t.Fatalf("GET → %s %v", got, err)
	}
	got, err = ParseHTTPMethod("head")
	if err != nil || got != http.MethodHead {
		t.Fatalf("head → %s %v", got, err)
	}
	got, err = ParseHTTPMethod(" Head ")
	if err != nil || got != http.MethodHead {
		t.Fatalf("trim HEAD → %s %v", got, err)
	}
	for _, s := range []string{"", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "getx"} {
		if _, e := ParseHTTPMethod(s); e == nil || e.Code != CodeUsageError {
			t.Errorf("ParseHTTPMethod(%q) 应 usage_error，得到 %v", s, e)
		}
	}
}

func TestParseHTTPHeader(t *testing.T) {
	t.Parallel()
	n, v, err := ParseHTTPHeader("X-Waitx:1")
	if err != nil || n != "X-Waitx" || v != "1" {
		t.Fatalf("got %q %q %v", n, v, err)
	}
	n, v, err = ParseHTTPHeader(" Authorization: Bearer a:b:c ")
	if err != nil || n != "Authorization" || v != "Bearer a:b:c" {
		t.Fatalf("冒号在值内：%q %q %v", n, v, err)
	}
	n, v, err = ParseHTTPHeader("X-Token:")
	if err != nil || n != "X-Token" || v != "" {
		t.Fatalf("空值应合法：%q %q %v", n, v, err)
	}
	if _, _, e := ParseHTTPHeader("nocolon"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("缺冒号应 invalid_input：%v", e)
	}
	if _, _, e := ParseHTTPHeader(":value"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空名应 invalid_input：%v", e)
	}
	if _, _, e := ParseHTTPHeader("  : x"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("trim 后空名应 invalid_input：%v", e)
	}
}

func TestParseHTTPUser(t *testing.T) {
	t.Parallel()
	u, p, err := ParseHTTPUser("waitx:secret")
	if err != nil || u != "waitx" || p != "secret" {
		t.Fatalf("got %q %q %v", u, p, err)
	}
	u, p, err = ParseHTTPUser(" waitx:p:w:d ")
	if err != nil || u != "waitx" || p != "p:w:d " {
		t.Fatalf("密码可含冒号且不 trim：%q %q %v", u, p, err)
	}
	u, p, err = ParseHTTPUser("waitx:")
	if err != nil || u != "waitx" || p != "" {
		t.Fatalf("空密码应合法：%q %q %v", u, p, err)
	}
	if _, _, e := ParseHTTPUser("nocolon"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("缺冒号应 invalid_input：%v", e)
	}
	if _, _, e := ParseHTTPUser(":secret"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空用户应 invalid_input：%v", e)
	}
	if _, _, e := ParseHTTPUser("  :secret"); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("trim 后空用户应 invalid_input：%v", e)
	}
	if _, _, e := ParseHTTPUser(""); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空串应 invalid_input：%v", e)
	}
}

func TestParseUnixTarget(t *testing.T) {
	t.Parallel()
	p, err := ParseUnixTarget("./no-such-waitx.sock")
	if err != nil || p != "./no-such-waitx.sock" {
		t.Fatalf("got %q %v", p, err)
	}
	p, err = ParseUnixTarget("  /tmp/waitx.sock  ")
	if err != nil || p != "/tmp/waitx.sock" {
		t.Fatalf("trim got %q %v", p, err)
	}
	if _, e := ParseUnixTarget(""); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空路径应 invalid_input：%v", e)
	}
	if _, e := ParseUnixTarget("   "); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空白路径应 invalid_input：%v", e)
	}
}
