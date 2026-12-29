package output

import (
	"fmt"
	"io"
	"runtime"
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
		return fmt.Sprintf("终止信号：%s（%d），来自直接子进程的等待状态。", signal.Name, signal.Number)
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
	v := report.Value
	hexInput := strings.HasPrefix(report.Input, "0x") || strings.HasPrefix(report.Input, "0X")
	if report.Code != nil {
		// Windows 只能取得状态值，不能据此断言子进程自行退出。
		if runtime.GOOS != "windows" {
			b.WriteString("正常退出，")
		}
		fmt.Fprintf(&b, "退出码：%d", *report.Code)
	} else if hexInput {
		b.WriteString(v.Hex)
	} else {
		b.WriteString(report.Input)
	}
	if len(report.Matches) == 0 {
		b.WriteString("  当前范围未收录。")
	}
	for i, m := range report.Matches {
		if i != 0 {
			b.WriteByte('\n')
		}
		fmt.Fprintf(&b, "  %s（%s）  %s", m.Name, domainLabel(m.Domain), m.Meaning)
	}
	if v.Signed < 0 {
		b.WriteByte('\n')
		if !hexInput {
			fmt.Fprintf(&b, "%s  ", v.Hex)
		}
		fmt.Fprintf(&b, "有符号 %d  无符号 %d", v.Signed, v.Unsigned)
	} else if hexInput {
		fmt.Fprintf(&b, "\n十进制 %d", v.Unsigned)
	} else {
		fmt.Fprintf(&b, "\n十六进制 %s", v.Hex)
	}
	return b.String()
}

func domainLabel(domain string) string {
	switch domain {
	case core.DomainPOSIX:
		return "POSIX/shell"
	case core.DomainWin32:
		return "Windows Win32"
	case core.DomainNTStatus:
		return "Windows NTSTATUS"
	default:
		return domain
	}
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
