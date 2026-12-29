// Package core 是 logx 的核心层：行解析、过滤与 LogReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 urlx 的 internal/urlx/core。禁止依赖 cli/output。
package core

import "time"

const (
	ToolName    = "logx"
	Version     = "0.19.0"
	CommandName = "logx"
)

const (
	ExitOK           = 0
	ExitIOError      = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitNotFound     = 4
	ExitPermission   = 5
	ExitTimeout      = 124
)

const (
	CodeUsageError       = "usage_error"
	CodeInvalidRecord    = "invalid_record"
	CodeInvalidInput     = "invalid_input"
	CodeInvalidEncoding  = "invalid_encoding"
	CodeBinaryFile       = "binary_file"
	CodeNotAFile         = "not_a_file"
	CodeNotFound         = "not_found"
	CodePermissionDenied = "permission_denied"
	CodeIOError          = "io_error"
	CodeTimeout          = "timeout"
)

const (
	LevelTrace   = "trace"
	LevelDebug   = "debug"
	LevelInfo    = "info"
	LevelWarn    = "warn"
	LevelError   = "error"
	LevelFatal   = "fatal"
	LevelUnknown = "unknown"
)

// Event 是一条日志事件（设计文档 §4.2）。
type Event struct {
	group         *groupKey // 仅静态分组时临时使用，事件不会进入窗口或暂存器。
	secondGroup   *groupKey
	checkedFields *fieldQuery // 仅在本次解析和筛选间有效，留存或换条件时可从 Raw 重新比较。
	fieldMismatch bool
	ratioMatch    bool
	Structured    bool      `json:"-"`
	Path          string    `json:"path"`
	Line          int       `json:"line"`
	Timestamp     *string   `json:"timestamp"`
	Level         string    `json:"level"`
	Message       string    `json:"message"`
	Raw           string    `json:"raw"`
	Role          string    `json:"role,omitempty"`
	Instant       time.Time `json:"-"`
	HasTime       bool      `json:"-"`
	Rank          int       `json:"-"`
	FileIndex     int       `json:"-"`
}

// LogReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type LogReport struct {
	Path          string   `json:"path"`
	Paths         []string `json:"paths"`
	Scanned       int      `json:"scanned"`
	Matched       int      `json:"matched"`
	Level         *string  `json:"level"`
	Since         *string  `json:"since"`
	Until         *string  `json:"until"`
	Contains      *string  `json:"contains,omitempty"`
	Regex         *string  `json:"regex,omitempty"`
	BeforeContext *int     `json:"before_context,omitempty"`
	AfterContext  *int     `json:"after_context,omitempty"`
	Fields        []string `json:"fields,omitempty"`
	Stats         *Stats   `json:"stats,omitempty"`
	Exclude       []string `json:"exclude"`
	Events        []Event  `json:"events"`
}

// Error 是 logx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次抽取的退出码、报告与顶层错误。
type Outcome struct {
	ExitCode int
	Report   *LogReport
	Err      *Error
}
