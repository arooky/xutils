package output

import (
	"fmt"
	"io"
	"strings"

	"github.com/xutils/xutils-go/internal/emptyx/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：遍历摘要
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

// WriteProgress 写一行 emptyx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatResult 人类轨结果块（stdout，同源 EmptyReport）。
func FormatResult(report *core.EmptyReport, quiet bool) string {
	if report == nil {
		return ""
	}
	var b strings.Builder
	for i, it := range report.Items {
		if i > 0 {
			b.WriteByte('\n')
		}
		if quiet {
			b.WriteString(it.Path)
			continue
		}
		b.WriteString(it.Kind)
		b.WriteByte('\t')
		b.WriteString(it.Path)
	}
	return b.String()
}

// WriteZero 按报告顺序写出路径原字节，避免下游把恰为 "-" 的路径解释为标准输入。
func WriteZero(w io.Writer, report *core.EmptyReport) error {
	for _, it := range report.Items {
		path := it.Path
		if path == "-" {
			path = "./-"
		}
		if _, err := io.WriteString(w, path+"\x00"); err != nil {
			return err
		}
	}
	return nil
}

// FormatError 带 emptyx: 前缀的错误行。
func FormatError(msg string) string {
	return "emptyx: " + msg
}

// FormatSummary 详细遍历摘要。
func FormatSummary(report *core.EmptyReport) string {
	if report == nil {
		return "emptyx: scanned"
	}
	return fmt.Sprintf(
		"emptyx: visited files=%d dirs=%d skipped_links=%d empty_files=%d empty_dirs=%d",
		report.VisitedFiles, report.VisitedDirs, report.SkippedLinks, report.EmptyFiles, report.EmptyDirs,
	)
}
