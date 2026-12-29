package output

import (
	"fmt"
	"io"
	"strings"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：查找中
	KindOK                // 绿色
	KindFatal             // 红色：用法错误
)

const (
	ansiReset  = "\033[0m"
	ansiYellow = "\033[33m"
	ansiGreen  = "\033[32m"
	ansiRed    = "\033[31m"
)

// Colorize 仅在 color=true 时包裹 ANSI；无色时信息不丢失。
func Colorize(s string, kind Kind, color bool) string {
	if !color {
		return s
	}
	var code string
	switch kind {
	case KindOK:
		code = ansiGreen
	case KindFatal:
		code = ansiRed
	default:
		code = ansiYellow
	}
	return code + s + ansiReset
}

// WriteProgress 写一行 dnsx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatResult 人类轨结果块（stdout，同源 LookupReport）。
func FormatResult(report *core.LookupReport, quiet bool) string {
	if report == nil {
		return ""
	}
	if report.HasAttempts() {
		return formatRepeat(report, quiet)
	}
	if report.Match != nil {
		return formatCompare(report, quiet)
	}
	if quiet {
		var ips []string
		for _, rec := range report.Records {
			ips = append(ips, rec.Value)
		}
		return strings.Join(ips, "\n")
	}
	var b strings.Builder
	writeCNAMEChain(&b, report.CNAME, "")
	writeRecordGroups(&b, report.Records, "")
	writeElapsed(&b, report.ElapsedMs)
	return b.String()
}

func formatCompare(report *core.LookupReport, quiet bool) string {
	if quiet {
		if *report.Match {
			return "true"
		}
		return "false"
	}
	var b strings.Builder
	if *report.Match && len(report.Records) == 0 {
		b.WriteString("记录集合一致，系统和指定服务器均无所求记录。\n")
	}
	b.WriteString("system:\n")
	sys := []core.Record{}
	if report.System != nil {
		sys = *report.System
	}
	writeRecordGroups(&b, sys, "  ")
	b.WriteString("server:\n")
	writeCNAMEChain(&b, report.CNAME, "  ")
	writeRecordGroups(&b, report.Records, "  ")
	if *report.Match {
		b.WriteString("match: true\n")
	} else {
		b.WriteString("match: false\n")
	}
	writeElapsed(&b, report.ElapsedMs)
	return b.String()
}

func formatRepeat(report *core.LookupReport, quiet bool) string {
	if quiet {
		if report.Match != nil && *report.Match {
			return "true"
		}
		return "false"
	}
	var b strings.Builder
	writeRepeatVerdict(&b, report)
	writeCNAMEChain(&b, report.CNAME, "")
	for i, att := range report.Attempts {
		fmt.Fprintf(&b, "attempt %d: %s\n", i+1, att.Status)
		writeAttemptRecords(&b, att)
	}
	writeRepeatSummary(&b, report)
	return b.String()
}

func writeRepeatVerdict(b *strings.Builder, r *core.LookupReport) {
	switch {
	case r.Completed != r.Requested:
		fmt.Fprintf(b, "已完成 %d/%d 轮，其中 %d 轮有所求记录。无法判断整组是否一致。\n", r.Completed, r.Requested, r.WithRecords)
	case r.Match == nil || !*r.Match:
		fmt.Fprintf(b, "记录集合不同，%d 轮中有 %d 轮取得所求记录。\n", r.Completed, r.WithRecords)
	case r.WithRecords == 0:
		fmt.Fprintf(b, "记录集合一致，%d 轮均无所求记录。\n", r.Completed)
	default:
		fmt.Fprintf(b, "记录集合一致，%d 轮均有所求记录。\n", r.Completed)
	}
}

func writeAttemptRecords(b *strings.Builder, a core.Attempt) {
	if a.Status == core.AttemptCompleted && len(a.Records) == 0 {
		b.WriteString("  无所求记录\n")
	}
	writeRecordGroups(b, a.Records, "  ")
}

func writeRepeatSummary(b *strings.Builder, report *core.LookupReport) {
	fmt.Fprintf(b, "completed: %d/%d\nmatch: %t\n", report.Completed, report.Requested, report.Match != nil && *report.Match)
	writeElapsed(b, report.ElapsedMs)
}

func writeCNAMEChain(b *strings.Builder, chain *[]string, indent string) {
	if chain == nil || len(*chain) == 0 {
		return
	}
	writeNamedGroup(b, "CNAME", *chain, indent)
}

func writeNamedGroup(b *strings.Builder, name string, vals []string, indent string) {
	b.WriteString(indent)
	b.WriteString(name)
	b.WriteString(":\n")
	for _, v := range vals {
		b.WriteString(indent)
		b.WriteString("  ")
		b.WriteString(v)
		b.WriteByte('\n')
	}
}

func writeRecordGroups(b *strings.Builder, recs []core.Record, indent string) {
	for _, rr := range []string{"A", "AAAA", "MX", "TXT", "NS", "CNAME", "PTR", "SOA"} {
		var vals []string
		for _, rec := range recs {
			if rec.Type == rr {
				vals = append(vals, formatRecordValue(rec))
			}
		}
		if len(vals) == 0 {
			continue
		}
		writeNamedGroup(b, rr, vals, indent)
	}
}

func formatRecordValue(rec core.Record) string {
	if rec.TTL == nil {
		return rec.Value
	}
	return fmt.Sprintf("%s ttl=%d", rec.Value, *rec.TTL)
}

func writeElapsed(b *strings.Builder, elapsedMs float64) {
	elapsed := time.Duration(elapsedMs * float64(time.Millisecond)).Round(100 * time.Microsecond)
	b.WriteString("elapsed: ")
	b.WriteString(elapsed.String())
}

// FormatError 带 dnsx: 前缀的错误行。
func FormatError(msg string) string {
	return "dnsx: " + msg
}

// FormatLookup 详细查找摘要。server 为空表示系统解析器。
func FormatLookup(network, name, server string, timeout time.Duration) string {
	if server == "" {
		return fmt.Sprintf("dnsx: lookup %s %s timeout=%s", network, name, timeout)
	}
	return fmt.Sprintf("dnsx: lookup %s %s @%s timeout=%s", network, name, server, timeout)
}
