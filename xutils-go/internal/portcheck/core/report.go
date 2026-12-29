// Package core 是 portcheck 的核心层：目标解析、一次性 TCP/UDP 探测与 CheckReport 数据模型。
//
// 独立于 waitx/retryx/sizex 的 internal 包。禁止依赖 cli/output；拨号通过 DialFunc 注入。
package core

import "time"

const (
	ToolName    = "portcheck"
	Version     = "0.5.0"
	CommandName = "portcheck"
)

// UDPPayload 是 v0.3 锁定的一次性 UDP 探测载荷：长度为 0 的空数据报（无应用数据）。
var UDPPayload = []byte{}

const (
	ExitOK           = 0
	ExitUnreachable  = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitInterrupted  = 130
	ExitSigTerm      = 143
)

const (
	CodeUnreachable  = "unreachable"
	CodeUsageError   = "usage_error"
	CodeInvalidInput = "invalid_input"
	CodeIOError      = "io_error"
)

// Status 用于文本第二列、静默输出和 JSON，独立于平台的错误描述。
const (
	StatusOpen          = "open"
	StatusReply         = "reply"
	StatusRefused       = "refused"
	StatusResolveFailed = "resolve_failed"
	StatusTimeout       = "timeout"
	StatusNoReply       = "no_reply"
	StatusUnreachable   = "unreachable"
)

const DefaultTimeout = 3 * time.Second

// CheckReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type CheckReport struct {
	Host        string  `json:"host"`
	Port        int     `json:"port"`
	Target      string  `json:"target"`
	Reachable   bool    `json:"reachable"`
	Status      string  `json:"status"`
	ElapsedMs   float64 `json:"elapsed_ms"`
	TimeoutMs   float64 `json:"timeout_ms"`
	LastMessage string  `json:"last_message"`
}

// Error 是 portcheck 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// DurationMs 把 duration 转为毫秒浮点。
func DurationMs(d time.Duration) float64 {
	return float64(d) / float64(time.Millisecond)
}
