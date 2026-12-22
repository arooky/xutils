// Package core 是 exitx 的核心层：状态码解析、常见表匹配与 ExplainReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 emptyx/dnsx 的 internal/*/core。禁止依赖 cli/output。
package core

const (
	ToolName    = "exitx"
	Version     = "0.5.0"
	CommandName = "exitx"
	CommandLast = "last"
	CommandRun  = "run"
	EnvLastExit = "LASTEXITCODE"
)

const (
	ExitOK           = 0
	ExitSpawnFailed  = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitNotFound     = 4
)

const (
	CodeUsageError      = "usage_error"
	CodeInvalidInput    = "invalid_input"
	CodeNoLast          = "no_last"
	CodeCommandNotFound = "command_not_found"
	CodeSpawnFailed     = "spawn_failed"
)

const (
	DomainPOSIX    = "posix"
	DomainWin32    = "win32"
	DomainNTStatus = "ntstatus"
	DomainErrno    = "errno"
)

// ValueBits 是同一 32 位模式的三种写法（设计文档 §4.2）。
type ValueBits struct {
	Unsigned uint32 `json:"unsigned"`
	Signed   int32  `json:"signed"`
	Hex      string `json:"hex"`
}

// Match 是一条域命中。
type Match struct {
	Domain  string `json:"domain"`
	Name    string `json:"name"`
	Meaning string `json:"meaning"`
}

// TerminationSignal 来自内核等待状态，独立于退出码表。
type TerminationSignal struct {
	Number int    `json:"number"`
	Name   string `json:"name"`
}

// ExplainReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type ExplainReport struct {
	Input   string             `json:"input,omitempty"`
	Argv    []string           `json:"argv,omitempty"`
	Code    *int               `json:"code,omitempty"`
	Value   ValueBits          `json:"value,omitzero"`
	Signal  *TerminationSignal `json:"signal,omitempty"`
	Matches []Match            `json:"matches"`
}

// Error 是 exitx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次解释的退出码、报告与顶层错误。
type Outcome struct {
	Command  string
	ExitCode int
	Report   *ExplainReport
	Err      *Error
}
