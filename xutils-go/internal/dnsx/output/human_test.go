package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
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

func TestFormatResultTTL(t *testing.T) {
	t.Parallel()
	ttl := uint32(300)
	rep := &core.LookupReport{
		Name:      "dnsx-stub.test",
		Types:     []string{"A"},
		Records:   []core.Record{{Type: "A", Value: "192.0.2.1", TTL: &ttl}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "A:\n  192.0.2.1 ttl=300") {
		t.Fatalf("ttl= 应在 value 旁：%q", got)
	}
	if FormatResult(rep, true) != "192.0.2.1" {
		t.Fatalf("quiet 不得含 ttl=：%q", FormatResult(rep, true))
	}
	zero := uint32(0)
	rep.Records[0].TTL = &zero
	if !strings.Contains(FormatResult(rep, false), "192.0.2.1 ttl=0") {
		t.Fatalf("TTL 0 仍应打印：%q", FormatResult(rep, false))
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

func TestFormatResultCNAMEChain(t *testing.T) {
	t.Parallel()
	chain := []string{"hop.dnsx-stub.test.", "dnsx-stub.test."}
	rep := &core.LookupReport{
		Name:      "alias.dnsx-stub.test",
		Types:     []string{"A"},
		Records:   []core.Record{{Type: "A", Value: "192.0.2.1"}},
		ElapsedMs: 1.2,
		CNAME:     &chain,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "CNAME:\n  hop.dnsx-stub.test.\n  dnsx-stub.test.") {
		t.Fatalf("链分组：%q", got)
	}
	if !strings.Contains(got, "A:\n  192.0.2.1") {
		t.Fatalf("A 仍在：%q", got)
	}
	if FormatResult(rep, true) != "192.0.2.1" {
		t.Fatalf("quiet 不得含链：%q", FormatResult(rep, true))
	}
}

func TestFormatResultTypeCNAME(t *testing.T) {
	t.Parallel()
	rep := &core.LookupReport{
		Name:      "alias.dnsx-stub.test",
		Types:     []string{"CNAME"},
		Records:   []core.Record{{Type: "CNAME", Value: "dnsx-stub.test."}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "CNAME:\n  dnsx-stub.test.") {
		t.Fatalf("CNAME 记录：%q", got)
	}
	if FormatResult(rep, true) != "dnsx-stub.test." {
		t.Fatalf("quiet CNAME：%q", FormatResult(rep, true))
	}
}

func TestFormatResultPTR(t *testing.T) {
	t.Parallel()
	rep := &core.LookupReport{
		Name:      "127.0.0.1",
		Types:     []string{"PTR"},
		Records:   []core.Record{{Type: "PTR", Value: "localhost."}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "PTR:\n  localhost.") {
		t.Fatalf("PTR 分组：%q", got)
	}
	if FormatResult(rep, true) != "localhost." {
		t.Fatalf("quiet PTR：%q", FormatResult(rep, true))
	}
}

func TestFormatResultSOA(t *testing.T) {
	t.Parallel()
	serial := uint32(2026010101)
	refresh := uint32(3600)
	retry := uint32(600)
	expire := uint32(86400)
	minimum := uint32(300)
	rep := &core.LookupReport{
		Name:  "dnsx-stub.test",
		Types: []string{"SOA"},
		Records: []core.Record{{
			Type:    "SOA",
			Value:   dnstest.StubSOAValue,
			MName:   dnstest.StubSOAMname,
			RName:   dnstest.StubSOARname,
			Serial:  &serial,
			Refresh: &refresh,
			Retry:   &retry,
			Expire:  &expire,
			Minimum: &minimum,
		}},
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.Contains(got, "SOA:\n  "+dnstest.StubSOAValue) {
		t.Fatalf("SOA 分组一行：%q", got)
	}
	if FormatResult(rep, true) != dnstest.StubSOAValue {
		t.Fatalf("quiet SOA：%q", FormatResult(rep, true))
	}

	zero := uint32(0)
	zeroRep := &core.LookupReport{
		Name:  "zero.soa.test",
		Types: []string{"SOA"},
		Records: []core.Record{{
			Type: "SOA", Value: "ns. a. 0 0 0 0 0", TTL: &zero,
			MName: "ns.", RName: "a.",
			Serial: &zero, Refresh: &zero, Retry: &zero, Expire: &zero, Minimum: &zero,
		}},
		ElapsedMs: 1,
	}
	if !strings.Contains(FormatResult(zeroRep, false), "ns. a. 0 0 0 0 0 ttl=0") {
		t.Fatalf("零值 SOA 人类轨：%q", FormatResult(zeroRep, false))
	}
}

func TestFormatResultRepeat(t *testing.T) {
	t.Parallel()
	ok := true
	rep := &core.LookupReport{
		Name:          "dnsx-stub.test",
		Types:         []string{"A"},
		Records:       []core.Record{{Type: "A", Value: "192.0.2.1"}},
		RepeatSummary: &core.RepeatSummary{Requested: 2, Completed: 2, WithRecords: 2},
		Attempts: []core.Attempt{
			{Status: core.AttemptCompleted, Records: []core.Record{{Type: "A", Value: "192.0.2.1"}}},
			{Status: core.AttemptCompleted, Records: []core.Record{{Type: "A", Value: "192.0.2.1"}}},
		},
		Match:     &ok,
		ElapsedMs: 1.2,
	}
	got := FormatResult(rep, false)
	if !strings.HasPrefix(got, "记录集合一致，2 轮均有所求记录。") || !strings.Contains(got, "attempt 1: completed\n  A:\n    192.0.2.1") {
		t.Fatalf("attempt 1：%q", got)
	}
	if !strings.Contains(got, "attempt 2: completed") || !strings.Contains(got, "completed: 2/2\nmatch: true") {
		t.Fatalf("attempt 2 / match：%q", got)
	}
	if FormatResult(rep, true) != "true" {
		t.Fatalf("quiet match：%q", FormatResult(rep, true))
	}
	no := false
	rep.Match = &no
	rep.Attempts[1].Records = []core.Record{{Type: "A", Value: "192.0.2.99"}}
	if FormatResult(rep, true) != "false" {
		t.Fatalf("quiet mismatch：%q", FormatResult(rep, true))
	}
	got = FormatResult(rep, false)
	if !strings.Contains(got, "192.0.2.99") || !strings.Contains(got, "match: false") {
		t.Fatalf("mismatch 人类轨：%q", got)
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
