// Package core 是 urlx 的核心层：URI 词法解析与 ParseReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 dnsx/exitx 的 internal/*/core。禁止依赖 cli/output。
package core

const (
	ToolName    = "urlx"
	Version     = "0.1.0"
	CommandName = "urlx"
)

const (
	ExitOK           = 0
	ExitUsage        = 2
	ExitInvalidInput = 3
)

const (
	CodeUsageError   = "usage_error"
	CodeInvalidInput = "invalid_input"
)

// QueryPair 是一条保序查询项。
type QueryPair struct {
	Key   string `json:"key"`
	Value string `json:"value"`
}

// ParseReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type ParseReport struct {
	Input      string      `json:"input"`
	Scheme     string      `json:"scheme"`
	User       string      `json:"user"`
	Password   string      `json:"password"`
	Host       string      `json:"host"`
	Port       string      `json:"port"`
	HostPort   string      `json:"host_port"`
	Path       string      `json:"path"`
	Opaque     string      `json:"opaque"`
	RawQuery   string      `json:"raw_query"`
	Query      []QueryPair `json:"query"`
	Fragment   string      `json:"fragment"`
	Normalized string      `json:"normalized"`
}

// Error 是 urlx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次解析的退出码、报告与顶层错误。
type Outcome struct {
	ExitCode int
	Report   *ParseReport
	Err      *Error
}
