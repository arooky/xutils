package output

import (
	"fmt"
	"io"
	"time"
)

// Kind 决定人类轨进度信息的颜色（设计文档 §6）。
type Kind int

const (
	KindFail  Kind = iota // 黄色：尝试失败
	KindOK                // 绿色：成功
	KindFatal             // 红色：超时/致命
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

// WriteProgress 写一行 retryx: 进度到 stderr。
func WriteProgress(w io.Writer, line string, kind Kind, color bool) {
	fmt.Fprintln(w, Colorize(line, kind, color))
}

// FormatAttemptFailed 生成失败进度文案。
func FormatAttemptFailed(attempt, max, exitCode int, timedOut, willRetry bool, nextDelay time.Duration) string {
	var suffix string
	if timedOut {
		suffix = fmt.Sprintf("retryx: attempt %d/%d failed (exit %d, timed out)", attempt, max, exitCode)
	} else if exitCode == 0 {
		suffix = fmt.Sprintf("retryx: 第 %d/%d 次命令退出码为 0，但未通过重试规则", attempt, max)
		if willRetry {
			suffix += fmt.Sprintf("，%s 后重试", nextDelay)
		}
		return suffix
	} else {
		suffix = fmt.Sprintf("retryx: attempt %d/%d failed (exit %d)", attempt, max, exitCode)
	}
	if willRetry {
		suffix += fmt.Sprintf(", retrying in %s...", nextDelay)
	}
	return suffix
}

// FormatAttemptOK 生成成功进度文案。
func FormatAttemptOK(attempt, max int) string {
	return fmt.Sprintf("retryx: attempt %d/%d succeeded", attempt, max)
}

// FormatInfo 生成带 retryx: 前缀的信息行。
func FormatInfo(msg string) string {
	return "retryx: " + msg
}

// FormatBackoff 生成 -v 退避细节。
func FormatBackoff(n int, factor float64, computed, jitter, actual time.Duration) string {
	return fmt.Sprintf("retryx: backoff n=%d factor=%g computed=%s jitter=%s actual=%s",
		n, factor, computed, jitter, actual)
}

// FormatProcess 生成 -vv 进程细节。
func FormatProcess(pid, attempt, max int) string {
	return fmt.Sprintf("retryx: pid=%d RETRYX_ATTEMPT=%d RETRYX_MAX_ATTEMPTS=%d", pid, attempt, max)
}
