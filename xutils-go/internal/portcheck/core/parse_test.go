package core

import (
	"testing"
	"time"
)

func TestParseDuration(t *testing.T) {
	t.Parallel()
	d, err := ParseDuration("--timeout", "3s")
	if err != nil || d != 3*time.Second {
		t.Fatalf("3s → %v %v", d, err)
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

func TestParseHostPort(t *testing.T) {
	t.Parallel()
	tg, err := ParseHostPort("127.0.0.1:1")
	if err != nil || tg.Host != "127.0.0.1" || tg.Port != 1 || tg.Address() != "127.0.0.1:1" {
		t.Fatalf("got %+v %v", tg, err)
	}
	tg, err = ParseHostPort("[::1]:8080")
	if err != nil || tg.Host != "::1" || tg.Port != 8080 || tg.Address() != "[::1]:8080" {
		t.Fatalf("ipv6 got %+v %v", tg, err)
	}
	if _, err = ParseHostPort("localhost"); err == nil {
		t.Fatal("缺端口应失败")
	}
	if _, err = ParseHostPort("localhost:99999"); err == nil {
		t.Fatal("端口越界应失败")
	}
	if _, err = ParseHostPort(":80"); err == nil {
		t.Fatal("空主机应失败")
	}
	if _, err = ParseHostPort("127.0.0.1:80-90"); err == nil {
		t.Fatal("端口范围应失败")
	}
}

func TestParseHostAndPort(t *testing.T) {
	t.Parallel()
	tg, err := ParseHostAndPort("127.0.0.1", "1")
	if err != nil || tg.Address() != "127.0.0.1:1" {
		t.Fatalf("got %+v %v", tg, err)
	}
	tg, err = ParseHostAndPort("::1", "80")
	if err != nil || tg.Host != "::1" || tg.Port != 80 || tg.Address() != "[::1]:80" {
		t.Fatalf("裸 IPv6 got %+v %v", tg, err)
	}
	if _, err = ParseHostAndPort("  ", "80"); err == nil {
		t.Fatal("空主机应失败")
	}
	if _, err = ParseHostAndPort("h", "nope"); err == nil {
		t.Fatal("非整数端口应失败")
	}
	if _, err = ParseHostAndPort("h", "0"); err == nil {
		t.Fatal("端口 0 应失败")
	}
}

func TestParseArgs(t *testing.T) {
	t.Parallel()
	tg, err := ParseArgs([]string{"127.0.0.1:22"})
	if err != nil || tg.Port != 22 {
		t.Fatalf("单参数 %+v %v", tg, err)
	}
	tg, err = ParseArgs([]string{"127.0.0.1", "22"})
	if err != nil || tg.Address() != "127.0.0.1:22" {
		t.Fatalf("双参数 %+v %v", tg, err)
	}
	if _, err = ParseArgs(nil); err == nil || err.Code != CodeUsageError {
		t.Fatalf("空参数应 usage_error：%v", err)
	}
	if _, err = ParseArgs([]string{"a", "b", "c"}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("三参数应 usage_error：%v", err)
	}
}

func TestTargetSyntax(t *testing.T) {
	for _, c := range []struct {
		one, host, port, canonical string
	}{
		{"127.0.0.1:00001", "127.0.0.1", "00001", "127.0.0.1:1"},
		{"[::1]:65535", "::1", "65535", "[::1]:65535"},
		{"[fe80::1%eth0]:80", "fe80::1%eth0", "80", "[fe80::1%eth0]:80"},
		{"[fe80::1%12]:80", "fe80::1%12", "80", "[fe80::1%12]:80"},
		{"[::ffff:127.0.0.1]:1", "::ffff:127.0.0.1", "1", "[::ffff:127.0.0.1]:1"},
		{" server-1.example.:80 ", " server-1.example. ", " 80 ", "server-1.example.:80"},
		{"_service.本地:80", "_service.本地", "80", "_service.本地:80"},
	} {
		for _, args := range [][]string{{c.one}, {c.host, c.port}} {
			target, e := ParseArgs(args)
			if e != nil || target.Address() != c.canonical {
				t.Fatalf("%q：target=%+v err=%v", args, target, e)
			}
		}
	}
}
