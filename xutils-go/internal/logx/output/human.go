package output

import (
	"fmt"
	"io"
	"strconv"
	"strings"
	"unicode/utf8"

	"github.com/xutils/xutils-go/internal/logx/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：摘要
	KindOK                // 绿色
	KindFatal             // 红色：用法/I/O 错误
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

// WriteProgress 写一行 logx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// TerminalText 仅在字段中出现不可打印字符时转义，保留普通路径和中文。
// 以字段为单位处理，避免把程序分隔列的制表符和换行一起转义。
func TerminalText(s string) string {
	if strings.IndexFunc(s, func(r rune) bool { return !strconv.IsPrint(r) || r == utf8.RuneError }) == -1 {
		return s
	}
	quoted := strconv.Quote(s)
	return quoted[1 : len(quoted)-1]
}

// FormatEvent 单条人类轨事件（-f 流式追加与 FormatResult 同源）。
// 启用上下文时 role 列插在时间戳之前；-q 仍只输出 message。未写 role 时布局不变。
func FormatEvent(ev core.Event, multiPath, quiet, terminal bool) string {
	if ev.Structured {
		quoted := strconv.Quote(ev.Message)
		ev.Message = quoted[1 : len(quoted)-1]
		quoted = strconv.Quote(ev.Path)
		ev.Path = quoted[1 : len(quoted)-1]
	} else if terminal {
		ev.Message = TerminalText(ev.Message)
		if multiPath {
			ev.Path = TerminalText(ev.Path)
		}
	}
	if quiet {
		return ev.Message
	}
	var b strings.Builder
	if multiPath {
		b.WriteString(ev.Path)
		b.WriteByte('\t')
	}
	if ev.Role != "" {
		b.WriteString(ev.Role)
		b.WriteByte('\t')
	}
	ts := "-"
	if ev.Timestamp != nil && *ev.Timestamp != "" {
		ts = *ev.Timestamp
	}
	level := ev.Level
	if level == "" || level == core.LevelUnknown {
		level = "-"
	}
	if terminal {
		ts = TerminalText(ts)
		level = TerminalText(level)
	}
	b.WriteString(ts)
	b.WriteByte('\t')
	b.WriteString(level)
	b.WriteByte('\t')
	b.WriteString(ev.Message)
	return b.String()
}

// FormatResult 人类轨时间线（stdout，同源 LogReport）。
func FormatResult(report *core.LogReport, quiet, terminal bool) string {
	if report == nil {
		return ""
	}
	multi := len(report.Paths) > 1 || uniqueEventPaths(report) > 1
	var b strings.Builder
	for i, ev := range report.Events {
		if i > 0 {
			b.WriteByte('\n')
		}
		b.WriteString(FormatEvent(ev, multi, quiet, terminal))
	}
	return b.String()
}

// FormatError 带 logx: 前缀的错误行。
func FormatError(msg string) string {
	return "logx: " + msg
}

// FormatSummary 详细摘要（-v）。
func FormatSummary(report *core.LogReport) string {
	if report == nil {
		return "logx: extract"
	}
	paths := "-"
	if report != nil && len(report.Paths) > 0 {
		paths = strings.Join(report.Paths, ",")
	} else if report != nil && report.Path != "" {
		paths = report.Path
	}
	return fmt.Sprintf("logx: paths=%s scanned=%d matched=%d", paths, report.Scanned, report.Matched)
}

// FormatFilter -vv 回显过滤条件。
func FormatFilter(report *core.LogReport) string {
	level := "-"
	if report != nil && report.Level != nil {
		level = *report.Level
	}
	since := "-"
	if report != nil && report.Since != nil {
		since = *report.Since
	}
	until := "-"
	if report != nil && report.Until != nil {
		until = *report.Until
	}
	line := fmt.Sprintf("logx: level=%s since=%s until=%s", level, since, until)
	if report != nil && report.Contains != nil {
		line += " contains=" + *report.Contains
	}
	if report != nil && report.Regex != nil {
		line += " regex=" + *report.Regex
	}
	if report != nil {
		for _, field := range report.Fields {
			line += " field=" + strconv.Quote(field)
		}
	}
	if report != nil && report.BeforeContext != nil {
		line += fmt.Sprintf(" before_context=%d", *report.BeforeContext)
	}
	if report != nil && report.AfterContext != nil {
		line += fmt.Sprintf(" after_context=%d", *report.AfterContext)
	}
	return line
}

func uniqueEventPaths(report *core.LogReport) int {
	if report == nil {
		return 0
	}
	seen := make(map[string]struct{}, len(report.Events))
	for _, ev := range report.Events {
		seen[ev.Path] = struct{}{}
	}
	return len(seen)
}
