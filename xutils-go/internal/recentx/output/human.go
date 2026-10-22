package output

import (
	"fmt"
	"io"
	"path/filepath"
	"strings"

	"github.com/xutils/xutils-go/internal/recentx/core"
)

// Kind 决定人类轨 stderr 信息的颜色（设计文档 §2.1）。
type Kind int

const (
	KindInfo  Kind = iota // 黄色：扫描摘要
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

// WriteProgress 写一行 recentx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatResult 人类轨结果块（stdout，同源 RecentReport）。
func FormatResult(report *core.RecentReport, quiet bool) string {
	if report == nil {
		return ""
	}
	if report.Group {
		return formatGrouped(report, quiet)
	}
	var b strings.Builder
	for i, it := range report.Files {
		if i > 0 {
			b.WriteByte('\n')
		}
		if quiet {
			b.WriteString(it.Path)
			continue
		}
		b.WriteString(displayStamp(it))
		b.WriteByte('\t')
		b.WriteString(it.Path)
	}
	return b.String()
}

func formatGrouped(report *core.RecentReport, quiet bool) string {
	if len(report.Groups) == 0 {
		return ""
	}
	extMode := report.GroupBy == core.GroupByExtension
	var b strings.Builder
	for i, g := range report.Groups {
		if i > 0 {
			b.WriteByte('\n')
			b.WriteByte('\n')
		}
		b.WriteString(groupTitle(g, extMode))
		for _, it := range g.Files {
			b.WriteByte('\n')
			name := filepath.Base(it.Path)
			if extMode {
				name = it.Path
			}
			if quiet {
				b.WriteString(name)
				continue
			}
			b.WriteString(displayStamp(it))
			b.WriteByte('\t')
			b.WriteString(name)
		}
	}
	return b.String()
}

func groupTitle(g core.FileGroup, extMode bool) string {
	if !extMode {
		return g.Dir
	}
	if g.Extension == nil || *g.Extension == "" {
		return "(no extension)"
	}
	return *g.Extension
}

func displayStamp(it core.FileEntry) string {
	if it.ChosenStamp != "" {
		return it.ChosenStamp
	}
	return it.Stamp
}

// FormatError 带 recentx: 前缀的错误行。
func FormatError(msg string) string {
	return "recentx: " + msg
}

// FormatSummary 详细扫描摘要。
func FormatSummary(report *core.RecentReport) string {
	if report == nil {
		return "recentx: scanned"
	}
	return fmt.Sprintf(
		"recentx: visited files=%d dirs=%d skipped_links=%d hits=%d",
		report.VisitedFiles, report.VisitedDirs, report.SkippedLinks, report.Count,
	)
}
