package core

import (
	"strings"
	"testing"
)

func TestParseHTTPSComponents(t *testing.T) {
	out := Parse("https://user@example.com:8443/api?a=1#result")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	r := out.Report
	if r.Scheme != "https" || r.User != "user" || r.Password != "" {
		t.Errorf("scheme/user/password: %+v", r)
	}
	if r.Host != "example.com" || r.Port != "8443" || r.HostPort != "example.com:8443" {
		t.Errorf("host/port: %+v", r)
	}
	if derefHostUnicode(r.HostUnicode) != "example.com" {
		t.Errorf("host_unicode=%q", derefHostUnicode(r.HostUnicode))
	}
	if r.Path != "/api" || r.Fragment != "result" || r.RawQuery != "a=1" {
		t.Errorf("path/query/fragment: %+v", r)
	}
	if len(r.Query) != 1 || r.Query[0].Key != "a" || r.Query[0].Value != "1" {
		t.Errorf("query=%+v", r.Query)
	}
	if r.Normalized != "https://user@example.com:8443/api?a=1#result" {
		t.Errorf("normalized=%q", r.Normalized)
	}
	if r.Input != "https://user@example.com:8443/api?a=1#result" {
		t.Errorf("input=%q", r.Input)
	}
}

func TestParseQueryOrderAndDuplicates(t *testing.T) {
	out := Parse("https://example.com/search?a=1&b=2&a=3")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	got := out.Report.Query
	want := []QueryPair{{"a", "1"}, {"b", "2"}, {"a", "3"}}
	if len(got) != len(want) {
		t.Fatalf("query=%+v", got)
	}
	for i := range want {
		if got[i] != want[i] {
			t.Fatalf("query[%d]=%+v want %+v", i, got[i], want[i])
		}
	}
}

func TestParsePlusIsNotSpace(t *testing.T) {
	out := Parse("https://example.com/?q=a+b")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if len(out.Report.Query) != 1 || out.Report.Query[0].Value != "a+b" {
		t.Fatalf("query=%+v", out.Report.Query)
	}
}

func TestParseUTF8Query(t *testing.T) {
	out := Parse("https://example.com/search?q=%E4%B8%AD%E6%96%87")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if len(out.Report.Query) != 1 || out.Report.Query[0].Key != "q" || out.Report.Query[0].Value != "中文" {
		t.Fatalf("query=%+v", out.Report.Query)
	}
}

func TestParseRelativeURI(t *testing.T) {
	out := Parse("/api?x=1")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Report.Scheme != "" || out.Report.Host != "" || out.Report.Path != "/api" {
		t.Errorf("relative: %+v", out.Report)
	}
	if len(out.Report.Query) != 1 || out.Report.Query[0].Key != "x" || out.Report.Query[0].Value != "1" {
		t.Errorf("query=%+v", out.Report.Query)
	}
}

func TestParseIPv6(t *testing.T) {
	out := Parse("http://[::1]:8080/health")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	r := out.Report
	if r.Host != "::1" || r.Port != "8080" || r.HostPort != "[::1]:8080" || r.Path != "/health" {
		t.Errorf("ipv6: %+v", r)
	}
}

func TestParseFileURINotOSPath(t *testing.T) {
	out := Parse("file:///C:/Windows")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Scheme != "file" {
		t.Errorf("scheme=%q", out.Report.Scheme)
	}
	if strings.ContainsAny(out.Report.Path, `\`) {
		t.Errorf("file URI 不应转成反斜杠路径：%q", out.Report.Path)
	}
}

func TestParseOpaqueMailto(t *testing.T) {
	out := Parse("mailto:a@b.example")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Scheme != "mailto" || out.Report.Opaque != "a@b.example" || out.Report.Host != "" {
		t.Errorf("mailto: %+v", out.Report)
	}
}

func TestParsePassword(t *testing.T) {
	out := Parse("https://user:secret@example.com/")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.User != "user" || out.Report.Password != "secret" {
		t.Errorf("userinfo: %+v", out.Report)
	}
}

func TestParseEmptyAndBlank(t *testing.T) {
	for _, in := range []string{"", "   ", "\t"} {
		out := Parse(in)
		if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
			t.Errorf("%q → %+v", in, out)
		}
	}
}

func TestParseUnencodedWhitespace(t *testing.T) {
	out := Parse("http://ex ample.com")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if !strings.Contains(out.Err.Message, "未编码空白") {
		t.Errorf("message=%q", out.Err.Message)
	}
}

func TestParseMalformedIPv6(t *testing.T) {
	out := Parse("http://[")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestParseFlagOnlyQuery(t *testing.T) {
	out := Parse("https://example.com/?a&b=")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	want := []QueryPair{{"a", ""}, {"b", ""}}
	if len(out.Report.Query) != 2 || out.Report.Query[0] != want[0] || out.Report.Query[1] != want[1] {
		t.Fatalf("query=%+v", out.Report.Query)
	}
}

func TestParseQueryNeverNil(t *testing.T) {
	out := Parse("https://example.com/")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Query == nil {
		t.Fatal("query 应为 [] 而非 nil")
	}
	if len(out.Report.Query) != 0 {
		t.Fatalf("query=%+v", out.Report.Query)
	}
}

func TestParseTrimSpace(t *testing.T) {
	out := Parse("  https://example.com/x  ")
	if out.ExitCode != ExitOK || out.Report.Input != "https://example.com/x" {
		t.Fatalf("%+v", out)
	}
}

func TestParseDashIsRelativePath(t *testing.T) {
	out := Parse("-")
	if out.ExitCode != ExitOK || out.Report == nil || out.Report.Path != "-" {
		t.Fatalf("core 层单独 - 仍是相对路径（CLI 才拦截 stdin）：%+v", out)
	}
}

func derefHostUnicode(p *string) string {
	if p == nil {
		return "<nil>"
	}
	return *p
}

func TestParseBadPercentKeepsRaw(t *testing.T) {
	out := Parse("https://example.com/?q=%zz")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if len(out.Report.Query) != 1 || out.Report.Query[0].Value != "%zz" {
		t.Fatalf("query=%+v", out.Report.Query)
	}
}

func TestParseChineseHostToALabel(t *testing.T) {
	out := Parse("https://例子.com/")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Report.Host != "xn--fsqu00a.com" {
		t.Errorf("host=%q", out.Report.Host)
	}
	if out.Report.HostPort != "xn--fsqu00a.com" {
		t.Errorf("host_port=%q", out.Report.HostPort)
	}
	if out.Report.Normalized != "https://xn--fsqu00a.com/" {
		t.Errorf("normalized=%q", out.Report.Normalized)
	}
	if out.Report.Input != "https://例子.com/" {
		t.Errorf("input 应保留原文：%q", out.Report.Input)
	}
	if derefHostUnicode(out.Report.HostUnicode) != "例子.com" {
		t.Errorf("host_unicode=%q", derefHostUnicode(out.Report.HostUnicode))
	}
}

func TestParseChineseHostKeepsPort(t *testing.T) {
	out := Parse("https://user@例子.com:8443/api")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	r := out.Report
	if r.Host != "xn--fsqu00a.com" || r.Port != "8443" || r.HostPort != "xn--fsqu00a.com:8443" {
		t.Errorf("host/port: %+v", r)
	}
	if derefHostUnicode(r.HostUnicode) != "例子.com" {
		t.Errorf("host_unicode=%q", derefHostUnicode(r.HostUnicode))
	}
	if r.User != "user" || r.Path != "/api" {
		t.Errorf("user/path: %+v", r)
	}
}

func TestParsePunycodeHostUnchanged(t *testing.T) {
	out := Parse("https://xn--fsqu00a.com/")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.Host != "xn--fsqu00a.com" || out.Report.Normalized != "https://xn--fsqu00a.com/" {
		t.Errorf("punycode 应原样：%+v", out.Report)
	}
	if derefHostUnicode(out.Report.HostUnicode) != "例子.com" {
		t.Errorf("host_unicode=%q", derefHostUnicode(out.Report.HostUnicode))
	}
}

func TestParseASCIIHostCaseUnchanged(t *testing.T) {
	out := Parse("https://Example.COM/")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.Host != "Example.COM" {
		t.Errorf("ASCII host 应保留大小写：%q", out.Report.Host)
	}
	if derefHostUnicode(out.Report.HostUnicode) != "Example.COM" {
		t.Errorf("ASCII host_unicode 应等于 host：%q", derefHostUnicode(out.Report.HostUnicode))
	}
}

func TestParseInvalidIDNA(t *testing.T) {
	out := Parse("https://-例子.com/")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if !strings.Contains(out.Err.Message, "非法 IDNA") {
		t.Errorf("message=%q", out.Err.Message)
	}
}

func TestParseToUnicodeFailureIsNull(t *testing.T) {
	out := Parse("https://xn--/")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("残缺 A-label 应解析成功：%+v", out)
	}
	if out.Report.Host != "xn--" {
		t.Errorf("host=%q", out.Report.Host)
	}
	if out.Report.HostUnicode != nil {
		t.Errorf("ToUnicode 失败应为 null：%q", derefHostUnicode(out.Report.HostUnicode))
	}
}

func TestParseIPv6HostUnicodeEqualsHost(t *testing.T) {
	out := Parse("https://[2001:db8::1]/")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Report.Host != "2001:db8::1" {
		t.Errorf("host=%q", out.Report.Host)
	}
	if derefHostUnicode(out.Report.HostUnicode) != "2001:db8::1" {
		t.Errorf("host_unicode=%q", derefHostUnicode(out.Report.HostUnicode))
	}
}

func TestParseRelativeEmptyHostUnicode(t *testing.T) {
	out := Parse("/api?x=1")
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Report.Host != "" {
		t.Errorf("host=%q", out.Report.Host)
	}
	if out.Report.HostUnicode == nil || *out.Report.HostUnicode != "" {
		t.Errorf("空 host 的 host_unicode 应为空串，得到 %q", derefHostUnicode(out.Report.HostUnicode))
	}
}
