// Package core 是 waitx 的核心层：等待循环、七种只读探测与 WaitReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 retryx 的 internal/retryx/core。
// 禁止依赖 cli/output；时钟、睡眠与探测通过接口注入。
package core

import (
	"strconv"
	"strings"
	"time"
	"unicode"
)

const (
	ToolName    = "waitx"
	Version     = "0.12.1"
	CommandName = "waitx"
)

const (
	ExitOK           = 0
	ExitNotReady     = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitPermission   = 5
	ExitTimeout      = 124
	ExitStartFailed  = 126 // 找到但无法启动（shell 惯例，对齐 retryx）
	ExitNotFound     = 127
	ExitInterrupted  = 130
	ExitSigTerm      = 143
)

const (
	CodeNotReady            = "not_ready"
	CodeTimeout             = "timeout"
	CodeUsageError          = "usage_error"
	CodeInvalidInput        = "invalid_input"
	CodePermissionDenied    = "permission_denied"
	CodeCommandNotFound     = "command_not_found"
	CodeCommandFailed       = "command_failed"
	CodeUnsupportedPlatform = "unsupported_platform"
)

// Kind 是目标类型名词（平坦式位置参数，不是子命令）。
type Kind string

const (
	KindFile Kind = "file"
	KindTCP  Kind = "tcp"
	KindHTTP Kind = "http"
	KindPid  Kind = "pid"
	KindUnix Kind = "unix"
	KindName Kind = "name"
	KindUDP  Kind = "udp"
)

// UDPPayload 是 v0.8 锁定的一次性 UDP 探测载荷：长度为 0 的空数据报（无应用数据）。
var UDPPayload = []byte{}

// HTTPHeader 是一条自定义请求头（v0.5）。
type HTTPHeader struct {
	Name  string
	Value string
}

const contentWindow = 1 << 20 // 1 MiB，--contains 读写窗口（设计文档 §2.3）

const onceZeroProbeTimeout = 5 * time.Second

// ExecReport 是探测成功后尝试执行 -- 命令的快照（设计文档 §4.2）。
type ExecReport struct {
	Argv     []string `json:"argv"`
	ExitCode int      `json:"exit_code"`
}

// WaitReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type WaitReport struct {
	Kind        string      `json:"kind"`
	Target      string      `json:"target"`
	Satisfied   bool        `json:"satisfied"`
	Once        bool        `json:"once"`
	Invert      bool        `json:"invert"`
	NonEmpty    bool        `json:"non_empty,omitempty"`
	Attempts    int         `json:"attempts"`
	ElapsedMs   float64     `json:"elapsed_ms"`
	TimeoutMs   *float64    `json:"timeout_ms"`
	IntervalMs  float64     `json:"interval_ms"`
	StableForMs *float64    `json:"stable_for_ms,omitempty"`
	LastMessage string      `json:"last_message"`
	Exec        *ExecReport `json:"exec,omitempty"`
}

// DisplayTarget 保留 JSON 的原始查询，终端上将特殊进程名限定为一行。
func (r *WaitReport) DisplayTarget() string {
	if r.Kind == string(KindName) && (strings.TrimSpace(r.Target) != r.Target ||
		strings.IndexFunc(r.Target, unicode.IsControl) >= 0 || strings.ContainsAny(r.Target, "\u2028\u2029")) {
		return strconv.Quote(r.Target)
	}
	return r.Target
}

// Error 是 waitx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// DurationMs 把 duration 转为毫秒浮点。
func DurationMs(d time.Duration) float64 {
	return float64(d) / float64(time.Millisecond)
}

// TimeoutMsPtr 在 timeout=0（不限时）时返回 nil，否则返回毫秒指针。
func TimeoutMsPtr(d time.Duration) *float64 {
	if d <= 0 {
		return nil
	}
	ms := DurationMs(d)
	return &ms
}
