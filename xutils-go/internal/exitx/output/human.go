package output

import (
	"fmt"
	"io"
	"strconv"
	"strings"

	"github.com/xutils/xutils-go/internal/exitx/core"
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

// WriteProgress 写一行 exitx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatResult 人类轨结果块（stdout，同源 ExplainReport）。
func FormatResult(report *core.ExplainReport, quiet bool) string {
	if report == nil {
		return ""
	}
	if signal := report.Signal; signal != nil {
		if quiet {
			return signal.Name
		}
		return fmt.Sprintf("命令：%s\n终止信号：%s（%d）", strings.Join(report.Argv, " "), signal.Name, signal.Number)
	}
	if quiet {
		if len(report.Matches) == 0 {
			return "unknown"
		}
		var names []string
		for _, m := range report.Matches {
			names = append(names, m.Name)
		}
		return strings.Join(names, "\n")
	}

	var b strings.Builder
	if report.Argv != nil || report.Code != nil {
		b.WriteString("命令：")
		b.WriteString(strings.Join(report.Argv, " "))
		b.WriteByte('\n')
		b.WriteString("退出码：")
		if report.Code != nil {
			b.WriteString(strconv.Itoa(*report.Code))
		}
		b.WriteString("\n\n")
	}
	b.WriteString("值：\n")
	b.WriteString("  ")
	b.WriteString(report.Value.Hex)
	b.WriteByte('\n')
	b.WriteString("  ")
	b.WriteString(strconv.FormatUint(uint64(report.Value.Unsigned), 10))
	b.WriteByte('\n')
	b.WriteString("  ")
	b.WriteString(strconv.FormatInt(int64(report.Value.Signed), 10))

	writeDomain := func(title, domain string) {
		var hits []core.Match
		for _, m := range report.Matches {
			if m.Domain == domain {
				hits = append(hits, m)
			}
		}
		if len(hits) == 0 {
			return
		}
		b.WriteString("\n\n")
		b.WriteString(title)
		b.WriteByte('\n')
		for _, m := range hits {
			b.WriteString("  ")
			b.WriteString(m.Name)
			b.WriteByte('\n')
			b.WriteString("    ")
			b.WriteString(m.Meaning)
		}
	}
	writeDomain("POSIX/shell:", core.DomainPOSIX)
	writeDomain("Windows Win32:", core.DomainWin32)
	writeDomain("Windows NTSTATUS:", core.DomainNTStatus)
	writeDomain("errno:", core.DomainErrno)

	if len(report.Matches) == 0 {
		b.WriteString("\n\n未收录的常见码。")
	}
	return b.String()
}

// FormatError 带 exitx: 前缀的错误行。
func FormatError(msg string) string {
	return "exitx: " + msg
}

// FormatSummary 详细解析摘要。
func FormatSummary(report *core.ExplainReport) string {
	if report == nil {
		return "exitx: explain"
	}
	if signal := report.Signal; signal != nil {
		return fmt.Sprintf("exitx: signal=%s number=%d", signal.Name, signal.Number)
	}
	return fmt.Sprintf("exitx: input=%s bits=%d matches=%d", report.Input, report.Value.Unsigned, len(report.Matches))
}

// FormatMatchLine 一条匹配的 verbose 行。
func FormatMatchLine(m core.Match) string {
	return fmt.Sprintf("exitx: %s %s", m.Domain, m.Name)
}
