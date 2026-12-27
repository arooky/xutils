package output

import (
	"fmt"
	"io"
	"time"
)

// Kind 决定人类轨进度信息的颜色（设计文档 §4.4）。
type Kind int

const (
	KindWait  Kind = iota // 黄色：探测中
	KindOK                // 绿色：就绪
	KindFatal             // 红色：超时/用法错误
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

// WriteProgress 写一行 waitx: 进度到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatReady 人类轨成功结果行（stdout）。
func FormatReady(kind, target string, elapsed time.Duration) string {
	return fmt.Sprintf("%s  %s  ready  %s", kind, target, elapsed.Round(100*time.Microsecond))
}

// FormatWaiting 开始等待的进度。
func FormatWaiting(kind, target string, timeout, interval time.Duration, invert bool) string {
	to := "none"
	if timeout > 0 {
		to = timeout.String()
	}
	var condition string
	switch kind {
	case "pid":
		condition = "等待 PID 退出"
		if invert {
			condition = "等待 PID 出现"
		}
	case "name":
		condition = "等待同名进程出现"
		if invert {
			condition = "等待同名进程全部退出"
		}
	default:
		return fmt.Sprintf("waitx: waiting for %s %s (timeout %s, interval %s)", kind, target, to, interval)
	}
	return fmt.Sprintf("waitx: %s %s（超时 %s，间隔 %s）", condition, target, to, interval)
}

// FormatProbe 单次探测进度。
func FormatProbe(attempt int, message string) string {
	return fmt.Sprintf("waitx: probe %d: %s", attempt, message)
}

// FormatNotReady --once 未就绪。
func FormatNotReady(kind, target, message string) string {
	return fmt.Sprintf("waitx: %s %s not ready (%s)", kind, target, message)
}

// FormatError 带 waitx: 前缀的错误行。
func FormatError(msg string) string {
	return "waitx: " + msg
}
