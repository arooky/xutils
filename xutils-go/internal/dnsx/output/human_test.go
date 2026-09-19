package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
)

func TestFormatResult(t *testing.T) {
	t.Parallel()
	rep := &core.LookupReport{
		Name:      "localhost",
		Types:     []string{"A", "AAAA"},
		Records:   []core.Record{{Type: "A", Value: "127.0.0.1"}, {Type: "AAAA", Value: "::1"}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "A:\n  127.0.0.1") {
		t.Fatalf("A 分组：%q", got)
	}
	if !strings.Contains(got, "AAAA:\n  ::1") {
		t.Fatalf("AAAA 分组：%q", got)
	}
	if !strings.Contains(got, "elapsed: ") {
		t.Fatalf("elapsed：%q", got)
	}
	quiet := FormatResult(rep, true)
	if quiet != "127.0.0.1\n::1" {
		t.Fatalf("quiet=%q", quiet)
	}
}

func TestFormatResultMX(t *testing.T) {
	t.Parallel()
	rep := &core.LookupReport{
		Name:      "localhost",
		Types:     []string{"MX"},
		Records:   []core.Record{{Type: "MX", Value: "10 mail.localhost"}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "MX:\n  10 mail.localhost") {
		t.Fatalf("MX 分组：%q", got)
	}
	if strings.Contains(got, "A:") {
		t.Fatalf("不应有 A：%q", got)
	}
	if FormatResult(rep, true) != "10 mail.localhost" {
		t.Fatalf("quiet MX：%q", FormatResult(rep, true))
	}
}

func TestFormatResultEmptyQuiet(t *testing.T) {
	t.Parallel()
	rep := &core.LookupReport{Name: "x", Records: []core.Record{}, ElapsedMs: 3}
	if got := FormatResult(rep, true); got != "" {
		t.Fatalf("quiet 无记录应空：%q", got)
	}
	got := FormatResult(rep, false)
	if strings.Contains(got, "A:") || !strings.Contains(got, "elapsed: ") {
		t.Fatalf("无分组仍有 elapsed：%q", got)
	}
}

func TestFormatResultCompare(t *testing.T) {
	t.Parallel()
	match := false
	sys := []core.Record{{Type: "A", Value: "127.0.0.1"}}
	rep := &core.LookupReport{
		Name:      "dnsx-stub.test",
		Types:     []string{"A"},
		Records:   []core.Record{{Type: "A", Value: "192.0.2.1"}},
		ElapsedMs: 1.2,
		System:    &sys,
		Match:     &match,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "system:\n  A:\n    127.0.0.1") {
		t.Fatalf("system 侧：%q", got)
	}
	if !strings.Contains(got, "server:\n  A:\n    192.0.2.1") {
		t.Fatalf("server 侧：%q", got)
	}
	if !strings.Contains(got, "match: false") {
		t.Fatalf("match：%q", got)
	}
	if FormatResult(rep, true) != "false" {
		t.Fatalf("quiet mismatch：%q", FormatResult(rep, true))
	}
	ok := true
	rep.Match = &ok
	if FormatResult(rep, true) != "true" {
		t.Fatalf("quiet match：%q", FormatResult(rep, true))
	}
}

func TestColorizeNoColorPreservesText(t *testing.T) {
	t.Parallel()
	s := FormatError("x")
	if Colorize(s, KindFatal, false) != s {
		t.Fatal("无色时不得改写文本")
	}
	if Colorize(s, KindFatal, true) == s {
		t.Fatal("有色时应包裹 ANSI")
	}
}
