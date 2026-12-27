// Package core 是 retryx 的核心层：退避公式、重试判定、调度循环与子进程接口。
//
// 本包独立于 sizex 的 internal/core（文件遍历），禁止依赖 cli/output。
// I/O 通过 Runner / Observer / SleepFunc 注入，便于纯逻辑单测。
package core

import "time"

// 工具元信息：envelope 与 --version 同源，避免第二份字面量。
const (
	ToolName    = "retryx"
	Version     = "0.5.0"
	CommandName = "retryx"
)

// 退出码常量（conventions §2 与设计文档 §15）。透传码不是常量。
const (
	ExitOK           = 0
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitTimeout      = 124
	ExitNotFound     = 127
	ExitStartFailed  = 126 // 找到但无法启动（shell 惯例）
	ExitInterrupted  = 130 // SIGINT
	ExitSigTerm      = 143 // SIGTERM
)

// machine code（设计文档 §4.3）。
const (
	CodeRetriesExhausted = "retries_exhausted"
	CodeNotRetryable     = "not_retryable"
	CodeTimeout          = "timeout"
	CodeInterrupted      = "interrupted"
	CodeCommandNotFound  = "command_not_found"
	CodeUsageError       = "usage_error"
	CodeInvalidInput     = "invalid_input"
	CodeFailOnTriggered  = "fail_on_triggered"
	CodeResourceError    = "resource_error"
)

// Strategy 是退避策略名。
type Strategy string

const (
	BackoffConstant    Strategy = "constant"
	BackoffLinear      Strategy = "linear"
	BackoffExponential Strategy = "exponential"
)

// ParseStrategy 解析 --backoff 值；非法时返回 false。
func ParseStrategy(s string) (Strategy, bool) {
	switch Strategy(s) {
	case BackoffConstant, BackoffLinear, BackoffExponential:
		return Strategy(s), true
	default:
		return "", false
	}
}

// AttemptRecord 是 history[] 元素（设计文档 §4.2），人类轨与 JSON 轨同源。
type AttemptRecord struct {
	Attempt       int     `json:"attempt"`
	ExitCode      int     `json:"exit_code"`
	DurationMs    float64 `json:"duration_ms"`
	DelayBeforeMs float64 `json:"delay_before_ms"`
	TimedOut      bool    `json:"timed_out"`
}

// RetryReport 是 envelope.result（设计文档 §4.2）。
type RetryReport struct {
	AttemptsUsed    int             `json:"attempts_used"`
	AttemptsMax     int             `json:"attempts_max"`
	FinalExitCode   int             `json:"final_exit_code"`
	TotalDurationMs float64         `json:"total_duration_ms"`
	Backoff         string          `json:"backoff"`
	History         []AttemptRecord `json:"history"`
	history         *historyStore
}

// Error 是 retryx 自身的结构化错误（非命令透传）。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// DurationMs 把 duration 转为毫秒浮点（JSON 字段单位）。
func DurationMs(d time.Duration) float64 {
	return float64(d) / float64(time.Millisecond)
}
