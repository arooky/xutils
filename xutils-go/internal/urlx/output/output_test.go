package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

func TestFormatResultComponents(t *testing.T) {
	s := FormatResult(&core.ParseReport{
		Scheme:   "https",
		User:     "user",
		Host:     "example.com",
		Port:     "8443",
		Path:     "/api",
		Query:    []core.QueryPair{{Key: "a", Value: "1"}},
		Fragment: "result",
	}, false)
	for _, want := range []string{
		"scheme: https",
		"user: user",
		"host: example.com",
		"port: 8443",
		"path: /api",
		"query:",
		"  a = 1",
		"fragment: result",
	} {
		if !strings.Contains(s, want) {
			t.Errorf("缺少 %q，得到 %q", want, s)
		}
	}
	if strings.Contains(s, "password:") || strings.Contains(s, "opaque:") {
		t.Errorf("空可选字段不应出现：%q", s)
	}
}

func TestFormatResultQuietNormalized(t *testing.T) {
	s := FormatResult(&core.ParseReport{Normalized: "https://example.com/"}, true)
	if s != "https://example.com/" {
		t.Errorf("quiet=%q", s)
	}
}

func TestFormatResultAlwaysListsCoreFields(t *testing.T) {
	s := FormatResult(&core.ParseReport{Path: "/api"}, false)
	for _, want := range []string{"scheme: ", "host: ", "port: ", "path: /api"} {
		if !strings.Contains(s, want) {
			t.Errorf("缺少 %q，得到 %q", want, s)
		}
	}
}

func TestFormatResultALabelShowsUnicode(t *testing.T) {
	uni := "例子.com"
	s := FormatResult(&core.ParseReport{
		Host:        "xn--fsqu00a.com",
		HostUnicode: &uni,
		Path:        "/",
	}, false)
	if !strings.Contains(s, "host: xn--fsqu00a.com (例子.com)") {
		t.Fatalf("Host 行应含 Unicode：%q", s)
	}
}

func TestFormatResultToUnicodeNullKeepsALabel(t *testing.T) {
	s := FormatResult(&core.ParseReport{
		Host:        "xn--",
		HostUnicode: nil,
		Path:        "/",
	}, false)
	if !strings.Contains(s, "host: xn--") {
		t.Fatalf("失败时应只写 host：%q", s)
	}
	if strings.Contains(s, "(") {
		t.Fatalf("null 时不应带括号：%q", s)
	}
}

func TestColorizeNoColorPreservesText(t *testing.T) {
	if Colorize("x", KindFatal, false) != "x" {
		t.Fatal("无色不得丢信息")
	}
	if !strings.Contains(Colorize("x", KindFatal, true), "x") {
		t.Fatal("着色不得丢信息")
	}
}

func TestFormatCodecSummary(t *testing.T) {
	s := FormatCodecSummary("encode", &core.CodecReport{Input: "ab", Output: "ab"})
	if !strings.Contains(s, "urlx: encode input_len=2 output_len=2") {
		t.Fatalf("%q", s)
	}
}

func TestFormatJoinSummary(t *testing.T) {
	s := FormatJoinSummary(&core.JoinReport{Base: "https://example.com/api/", Ref: "../users"})
	if s != "urlx: join base=https://example.com/api/ ref=../users" {
		t.Fatalf("%q", s)
	}
}

func TestFormatSummariesRedactPassword(t *testing.T) {
	parseLine := FormatSummary(&core.ParseReport{
		Input:  "https://user:s3cret@example.com/x",
		Scheme: "https",
		Host:   "example.com",
	})
	if strings.Contains(parseLine, "s3cret") || !strings.Contains(parseLine, "user:***@example.com/x") {
		t.Fatalf("parse 摘要：%q", parseLine)
	}
	joinLine := FormatJoinSummary(&core.JoinReport{
		Base: "https://user:s3cret@example.com/api/",
		Ref:  "../users",
	})
	if strings.Contains(joinLine, "s3cret") {
		t.Fatalf("join 摘要：%q", joinLine)
	}
	setLine := FormatSetSummary(&core.SetReport{
		Input: "https://user:s3cret@example.com/",
		Set:   []core.QueryPair{{Key: "q", Value: "1"}},
	})
	if strings.Contains(setLine, "s3cret") || !strings.Contains(setLine, "keys=q") {
		t.Fatalf("set 摘要：%q", setLine)
	}
}

func TestFormatSetSummary(t *testing.T) {
	s := FormatSetSummary(&core.SetReport{
		Input: "https://example.com/search?q=old",
		Set:   []core.QueryPair{{Key: "q", Value: "xutils"}},
	})
	if s != "urlx: set input=https://example.com/search?q=old keys=q" {
		t.Fatalf("%q", s)
	}
}
