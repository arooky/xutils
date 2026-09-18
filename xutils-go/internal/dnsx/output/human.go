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
	if quiet {
		var ips []string
		for _, rec := range report.Records {
			ips = append(ips, rec.Value)
		}
		return strings.Join(ips, "\n")
	}
	var b strings.Builder
	writeGroup := func(rr string) {
		var vals []string
		for _, rec := range report.Records {
			if rec.Type == rr {
				vals = append(vals, rec.Value)
			}
		}
		if len(vals) == 0 {
			return
		}
		b.WriteString(rr)
		b.WriteString(":\n")
		for _, v := range vals {
			b.WriteString("  ")
			b.WriteString(v)
			b.WriteByte('\n')
		}
	}
	writeGroup("A")
	writeGroup("AAAA")
	writeGroup("MX")
	writeGroup("TXT")
	writeGroup("NS")
	elapsed := time.Duration(report.ElapsedMs * float64(time.Millisecond)).Round(100 * time.Microsecond)
	b.WriteString("elapsed: ")
	b.WriteString(elapsed.String())
	return b.String()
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
