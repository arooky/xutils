package core

import (
	"net/url"
	"testing"
)

func TestNormalizeStripsHTTPSDefaultPort(t *testing.T) {
	out := ParseWith("https://example.com:443/a", true)
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	r := out.Report
	if r.Normalized != "https://example.com/a" {
		t.Errorf("normalized=%q", r.Normalized)
	}
	if r.Port != "443" || r.HostPort != "example.com:443" {
		t.Errorf("分量仍应反映原文端口：port=%q host_port=%q", r.Port, r.HostPort)
	}
}

func TestNormalizeOffKeepsExplicitDefaultPort(t *testing.T) {
	out := Parse("https://example.com:443/a")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Normalized != "https://example.com:443/a" {
		t.Errorf("缺省应与 String() 一致：%q", out.Report.Normalized)
	}
}

func TestNormalizeStripsHTTPDefaultPortWithoutAddingSlash(t *testing.T) {
	raw := "http://example.com:80"
	parsed, err := url.Parse(raw)
	if err != nil {
		t.Fatal(err)
	}
	stdlib := parsed.String()
	if stdlib != "http://example.com:80" {
		t.Fatalf("标准库 String()=%q，测试假设已变，勿擅自补 /", stdlib)
	}

	out := ParseWith(raw, true)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Normalized != "http://example.com" {
		t.Errorf("应剥 :80 且不补 /：%q", out.Report.Normalized)
	}
	if out.Report.Path != "" {
		t.Errorf("空 path 应保持：%q", out.Report.Path)
	}
}

func TestNormalizeKeepsNonDefaultPort(t *testing.T) {
	out := ParseWith("https://example.com:8443/a", true)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Normalized != "https://example.com:8443/a" {
		t.Errorf("非默认端口应保留：%q", out.Report.Normalized)
	}
}

func TestNormalizeDoesNotStripWrongSchemeDefault(t *testing.T) {
	out := ParseWith("http://example.com:443/a", true)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Normalized != "http://example.com:443/a" {
		t.Errorf("http 的 443 不是默认端口：%q", out.Report.Normalized)
	}
}

func TestNormalizeIPv6DefaultPort(t *testing.T) {
	out := ParseWith("https://[::1]:443/a", true)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Normalized != "https://[::1]/a" {
		t.Errorf("IPv6 应保留方括号并剥 :443：%q", out.Report.Normalized)
	}
	if out.Report.Port != "443" || out.Report.HostPort != "[::1]:443" || out.Report.Host != "::1" {
		t.Errorf("分量仍应反映原文：%+v", out.Report)
	}
}

func TestNormalizeIPv6ZoneKeepsBrackets(t *testing.T) {
	out := ParseWith("http://[fe80::1%25eth0]:80/", true)
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Report.Normalized != "http://[fe80::1%25eth0]/" {
		t.Errorf("zone 应保留方括号：%q", out.Report.Normalized)
	}
	if out.Report.Port != "80" || out.Report.HostPort != "[fe80::1%eth0]:80" {
		t.Errorf("分量仍应反映原文端口：port=%q host_port=%q", out.Report.Port, out.Report.HostPort)
	}
	plain := Parse("http://[::1]:80")
	norm := ParseWith("http://[::1]:80", true)
	if plain.Report.Normalized != "http://[::1]:80" {
		t.Errorf("缺省应保留 :80：%q", plain.Report.Normalized)
	}
	if norm.Report.Normalized != "http://[::1]" || norm.Report.Path != "" || norm.Report.Port != "80" {
		t.Errorf("剥 :80 且不补 /：norm=%q path=%q port=%q", norm.Report.Normalized, norm.Report.Path, norm.Report.Port)
	}
}

func TestNormalizeKeepsPasswordOnlyInQuietURL(t *testing.T) {
	out := ParseWith("https://user:s3cret@[::1]:443/a", true)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Normalized != "https://user:***@[::1]/a" || out.Report.QuietURL() != "https://user:s3cret@[::1]/a" {
		t.Errorf("normalized=%q", out.Report.Normalized)
	}
	if out.Report.Password != "***" || out.Report.Port != "443" || out.Report.HostPort != "[::1]:443" {
		t.Errorf("结果字段应遮蔽密码并保留原文端口：%+v", out.Report)
	}
}

func TestNormalizeJoinStrips443(t *testing.T) {
	out := JoinWith("https://example.com:443/api/", "../a", true)
	if out.ExitCode != ExitOK || out.Join == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Join.Resolved != "https://example.com/a" {
		t.Errorf("resolved=%q", out.Join.Resolved)
	}
}

func TestNormalizeSetStrips443(t *testing.T) {
	out := SetWith("https://example.com:443/search?q=old", []string{"q=xutils"}, true)
	if out.ExitCode != ExitOK || out.Set == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Set.Href != "https://example.com/search?q=xutils" {
		t.Errorf("href=%q", out.Set.Href)
	}
}
