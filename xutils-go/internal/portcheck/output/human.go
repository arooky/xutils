package output

import (
	"fmt"
	"io"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/xutils/xutils-go/internal/portcheck/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：拨号中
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

// WriteProgress 写一行 portcheck: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatResult 人类轨结果行（stdout，同源 CheckReport）。
func FormatResult(report *core.CheckReport, quiet bool) string {
	if report == nil {
		return ""
	}
	state := "closed"
	if report.Reachable {
		state = "open"
	}
	if quiet {
		return state
	}
	elapsed := time.Duration(report.ElapsedMs * float64(time.Millisecond))
	if report.Reachable {
		return fmt.Sprintf("%s  %s  %s", report.Target, state, elapsed.Round(100*time.Microsecond))
	}
	return fmt.Sprintf("%s  %s  %s  %s", report.Target, state, elapsed.Round(100*time.Microsecond), report.LastMessage)
}

// TargetWidth 返回批处理 target 列宽：本批最长规范化目标的码点数。
func TargetWidth(targets []core.Target) int {
	w := 0
	for _, t := range targets {
		if n := utf8.RuneCountInString(t.Address()); n > w {
			w = n
		}
	}
	return w
}

// FormatBatchResult 批处理人类轨一行：target 列左对齐到 width，state 列宽 6；行尾无多余空白。
func FormatBatchResult(report *core.CheckReport, width int, quiet bool) string {
	if report == nil {
		return ""
	}
	state := "closed"
	if report.Reachable {
		state = "open"
	}
	if quiet {
		return state
	}
	pad := width - utf8.RuneCountInString(report.Target)
	if pad < 0 {
		pad = 0
	}
	elapsed := time.Duration(report.ElapsedMs * float64(time.Millisecond)).Round(100 * time.Microsecond)
	line := fmt.Sprintf("%s%s  %-6s  %s", report.Target, strings.Repeat(" ", pad), state, elapsed)
	if !report.Reachable {
		line += "  " + report.LastMessage
	}
	return line
}

// FormatError 带 portcheck: 前缀的错误行。
func FormatError(msg string) string {
	return "portcheck: " + msg
}

// FormatDial 详细拨号摘要（network 为 tcp / tcp4 / tcp6 / udp / udp4 / udp6；空则 tcp）。
func FormatDial(network, target string) string {
	if network == "" {
		network = "tcp"
	}
	return "portcheck: dial " + network + " " + target
}
