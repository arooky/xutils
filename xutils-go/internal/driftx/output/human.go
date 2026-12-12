package output

import (
	"fmt"
	"io"
	"strconv"
	"strings"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

// Kind 决定人类轨 stderr 信息的颜色。
type Kind int

const (
	KindInfo Kind = iota
	KindOK
	KindFatal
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

// WriteProgress 写一行 driftx: 信息到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatSnapshot 人类轨 snapshot 结果。
func FormatSnapshot(r *core.SnapshotReport, quiet bool) string {
	if r == nil {
		return ""
	}
	if quiet {
		return r.File
	}
	written := "false"
	if r.Written {
		written = "true"
	}
	osName := ""
	if r.Snapshot != nil {
		osName = r.Snapshot.OS
	}
	lines := []string{
		"file     " + r.File,
		"written  " + written,
		"os       " + osName,
		"path     " + strconv.Itoa(r.PathCount),
		"tools    " + strconv.Itoa(r.ToolsFound) + "/" + strconv.Itoa(r.ToolsTotal) + " found",
		"env      " + strconv.Itoa(r.EnvSet) + "/" + strconv.Itoa(r.EnvTotal) + " set",
	}
	if r.Snapshot != nil && r.Snapshot.Schema == core.StateSchema {
		lines = append(lines, "变量模式  仅记录状态，未记录原值")
	}
	return strings.Join(lines, "\n")
}

// FormatDiff 人类轨 diff 结果。
func FormatDiff(r *core.DiffReport, quiet bool) string {
	if r == nil {
		return ""
	}
	if quiet {
		return formatDiffQuiet(r)
	}
	var b strings.Builder
	b.WriteString("left       ")
	b.WriteString(r.Left)
	b.WriteString("\nright      ")
	b.WriteString(r.Right)
	appendLimits(&b, r)
	b.WriteString("\nidentical  ")
	if r.Identical {
		b.WriteString("true")
		return b.String()
	}
	b.WriteString("false")
	appendDiffBody(&b, r)
	return b.String()
}

// FormatCheck 人类轨 check 结果。差异段与 diff 同一投影；左右明确为基线与 current。
func FormatCheck(r *core.CheckReport, quiet bool) string {
	if r == nil || r.Diff == nil {
		return ""
	}
	if quiet {
		return formatDiffQuiet(r.Diff)
	}
	var b strings.Builder
	b.WriteString("baseline   ")
	b.WriteString(r.Baseline)
	b.WriteString("\ncurrent    ")
	b.WriteString(core.CurrentSide)
	if r.UseSnapshotScope {
		b.WriteString("\n采集范围   复用状态快照名单  " + strings.Join(r.Scope, ","))
		if r.ToolsComparison == "location_only" {
			b.WriteString("\n工具       仅比较位置，未核验版本")
		}
	}
	appendLimits(&b, r.Diff)
	b.WriteString("\nidentical  ")
	if r.Diff.Identical {
		b.WriteString("true")
		return b.String()
	}
	b.WriteString("false")
	appendDiffBody(&b, r.Diff)
	return b.String()
}

func appendLimits(b *strings.Builder, r *core.DiffReport) {
	if r.EnvComparison != "" {
		b.WriteString("\nenv        仅比较状态，未比较原值")
	}
	if len(r.ScopeGaps) > 0 {
		b.WriteString("\n采集记录不全或范围未知  " + strings.Join(r.ScopeGaps, ","))
	}
	if len(r.ScopeMismatch) > 0 {
		b.WriteString("\n双方采集记录范围不同    " + strings.Join(r.ScopeMismatch, ","))
	}
}

func appendDiffBody(b *strings.Builder, r *core.DiffReport) {
	if r.OSChanged {
		b.WriteString("\nos         changed")
	}
	if r.ArchChanged {
		b.WriteString("\narch       changed")
	}
	if !r.Path.Equal {
		b.WriteString("\npath:")
		if r.Path.Reordered {
			b.WriteString("\n  reordered")
		}
		for _, p := range r.Path.Removed {
			b.WriteString("\n  - ")
			b.WriteString(p)
		}
		for _, p := range r.Path.Added {
			b.WriteString("\n  + ")
			b.WriteString(p)
		}
	}
	if len(r.Tools) > 0 {
		b.WriteString("\ntools:")
		for _, c := range r.Tools {
			b.WriteString("\n  ")
			b.WriteString(c.Name)
			b.WriteString("  ")
			b.WriteString(c.Change)
		}
	}
	if len(r.Env) > 0 {
		b.WriteString("\nenv:")
		for _, c := range r.Env {
			b.WriteString("\n  ")
			b.WriteString(c.Name)
			b.WriteString("  ")
			b.WriteString(c.Change)
			if r.EnvComparison != "" {
				fmt.Fprintf(b, "  %s -> %s", ptr(c.Left), ptr(c.Right))
			}
		}
	}
}

func formatDiffQuiet(r *core.DiffReport) string {
	if r.Identical {
		return ""
	}
	var lines []string
	for _, s := range r.ScopeMismatch {
		lines = append(lines, "scope "+s)
	}
	if r.OSChanged {
		lines = append(lines, "os")
	}
	if r.ArchChanged {
		lines = append(lines, "arch")
	}
	if r.Path.Reordered {
		lines = append(lines, "path reordered")
	}
	for _, p := range r.Path.Removed {
		lines = append(lines, "path - "+p)
	}
	for _, p := range r.Path.Added {
		lines = append(lines, "path + "+p)
	}
	for _, c := range r.Tools {
		lines = append(lines, "tool "+c.Name)
	}
	for _, c := range r.Env {
		lines = append(lines, "env "+c.Name)
	}
	return strings.Join(lines, "\n")
}

// FormatError 带 driftx: 前缀的错误行。
func FormatError(msg string) string {
	return "driftx: " + msg
}

// FormatSnapshotVerbose snapshot -v 写 stderr。
func FormatSnapshotVerbose(r *core.SnapshotReport) string {
	if r == nil || r.Snapshot == nil {
		return "driftx: snapshot"
	}
	return fmt.Sprintf("driftx: captured_at=%s hostname=%s", r.Snapshot.CapturedAt, r.Snapshot.Hostname)
}

// FormatCheckVerbose check -v 写 stderr：基线、current、本次采集时间，以及 diff 的左右值。
func FormatCheckVerbose(r *core.CheckReport) string {
	if r == nil || r.Diff == nil {
		return "driftx: check"
	}
	head := fmt.Sprintf("driftx: baseline=%s current=%s captured_at=%s", r.Baseline, core.CurrentSide, r.CapturedAt)
	return head + "\n" + FormatDiffVerbose(r.Diff)
}

// FormatDiffVerbose diff -v 写 stderr：变更项的左右值。
func FormatDiffVerbose(r *core.DiffReport) string {
	if r != nil && r.Identical && r.EnvComparison != "" {
		return "driftx: 选中记录一致，变量仅比较状态，未比较原值"
	}
	if r == nil || r.Identical {
		return "driftx: identical"
	}
	var b strings.Builder
	b.WriteString("driftx: differ")
	for _, c := range r.Tools {
		b.WriteString(fmt.Sprintf("\ndriftx: tool %s %s left=%s right=%s", c.Name, c.Change, ptr(c.Left), ptr(c.Right)))
	}
	for _, c := range r.Env {
		b.WriteString(fmt.Sprintf("\ndriftx: env %s %s left=%s right=%s", c.Name, c.Change, ptr(c.Left), ptr(c.Right)))
	}
	return b.String()
}

func ptr(p *string) string {
	if p == nil {
		return "<null>"
	}
	return *p
}
