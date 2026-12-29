package output

import (
	"fmt"
	"io"
	"strconv"
	"strings"
	"unicode"
	"unicode/utf8"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：解析摘要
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

// WriteProgress 写一行 urlx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(DisplayField(line), kind, color))
}

// DisplayField 在人类轨同时转义反斜杠和控制字符，避免字面量冒充转义序列。
func DisplayField(s string) string {
	var b strings.Builder
	start := 0
	for i, r := range s {
		if r == utf8.RuneError {
			if _, size := utf8.DecodeRuneInString(s[i:]); size == 1 {
				b.WriteString(s[start:i])
				fmt.Fprintf(&b, "\\x%02x", s[i])
				start = i + 1
				continue
			}
		}
		if r == '\\' || unicode.IsControl(r) || r == '\u2028' || r == '\u2029' || unicode.Is(unicode.Bidi_Control, r) {
			b.WriteString(s[start:i])
			quoted := strconv.QuoteRune(r)
			b.WriteString(quoted[1 : len(quoted)-1])
			start = i + utf8.RuneLen(r)
		}
	}
	if start == 0 {
		return s
	}
	b.WriteString(s[start:])
	return b.String()
}

// FormatResult 人类轨结果块（stdout，同源 ParseReport）。
func FormatResult(report *core.ParseReport, quiet bool) string {
	if report == nil {
		return ""
	}
	if quiet {
		return report.QuietURL()
	}

	var b strings.Builder
	writeField(&b, "scheme", report.Scheme, true)
	writeField(&b, "user", report.User, false)
	writeField(&b, "password", report.Password, false)
	writeField(&b, "host", formatHost(report.Host, report.HostUnicode), true)
	writeField(&b, "port", report.Port, true)
	writeField(&b, "path", report.Path, true)
	writeField(&b, "opaque", report.Opaque, false)
	if len(report.Query) > 0 {
		if b.Len() > 0 {
			b.WriteByte('\n')
		}
		b.WriteString("query:")
		for _, q := range report.Query {
			b.WriteString("\n  ")
			b.WriteString(DisplayField(q.Key))
			b.WriteString(" = ")
			b.WriteString(DisplayField(q.Value))
		}
	}
	writeField(&b, "fragment", report.Fragment, false)
	return b.String()
}

// formatHost 人类轨 Host 行：A-label 旁展示 Unicode；ASCII 相等或 ToUnicode 失败则只写 host。
func formatHost(host string, unicode *string) string {
	if unicode != nil && *unicode != host {
		return host + " (" + *unicode + ")"
	}
	return host
}

func writeField(b *strings.Builder, name, value string, always bool) {
	if !always && value == "" {
		return
	}
	if b.Len() > 0 {
		b.WriteByte('\n')
	}
	b.WriteString(name)
	b.WriteString(": ")
	b.WriteString(DisplayField(value))
}

// FormatError 带 urlx: 前缀的错误行。
func FormatError(msg string) string {
	return "urlx: " + DisplayField(msg)
}

// FormatSummary 详细解析摘要。
func FormatSummary(report *core.ParseReport) string {
	if report == nil {
		return "urlx: parse"
	}
	return core.RedactPassword(fmt.Sprintf("urlx: input=%s scheme=%s host=%s", report.Input, report.Scheme, report.Host))
}

// FormatQueryCount -vv 追加的 query 项数。
func FormatQueryCount(report *core.ParseReport) string {
	n := 0
	if report != nil {
		n = len(report.Query)
	}
	return fmt.Sprintf("urlx: query_pairs=%d", n)
}

// FormatCodecSummary encode/decode 的 -v 摘要。
func FormatCodecSummary(command string, report *core.CodecReport) string {
	if report == nil {
		return "urlx: " + command
	}
	return fmt.Sprintf("urlx: %s input_len=%d output_len=%d", command, len(report.Input), len(report.Output))
}

// FormatJoinSummary join 的 -v 摘要。
func FormatJoinSummary(report *core.JoinReport) string {
	if report == nil {
		return "urlx: join"
	}
	return fmt.Sprintf("urlx: join base=%s ref=%s", core.RedactPassword(report.Base), core.RedactPassword(report.Ref))
}

// FormatSetSummary set 的 -v 摘要。
func FormatSetSummary(report *core.SetReport) string {
	if report == nil {
		return "urlx: set"
	}
	keys := make([]string, 0, len(report.Set))
	for _, p := range report.Set {
		keys = append(keys, p.Key)
	}
	return core.RedactPassword(fmt.Sprintf("urlx: set input=%s keys=%s", report.Input, strings.Join(keys, ",")))
}
