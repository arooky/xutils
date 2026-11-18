// Package core 是 emptyx 的核心层：只读遍历、空文件/空目录判定与 EmptyReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 dnsx 的 internal/dnsx/core。禁止依赖 cli/output。
package core

import "fmt"

const (
	ToolName    = "emptyx"
	Version     = "0.4.2"
	CommandName = "emptyx"
)

const (
	ExitOK           = 0
	ExitPartial      = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitNotFound     = 4
	ExitPermission   = 5
	ExitInterrupted  = 130
	ExitSigTerm      = 143
)

const (
	KindFile = "file"
	KindDir  = "dir"
)

const (
	CodeNotFound         = "not_found"
	CodePermissionDenied = "permission_denied"
	CodePartialFailure   = "partial_failure"
	CodeIOError          = "io_error"
	CodeUsageError       = "usage_error"
	CodeInvalidInput     = "invalid_input"
	CodeInvalidMaxDepth  = "invalid_max_depth"
	CodeInvalidExclude   = "invalid_exclude"
	CodeSymlinkLoop      = "symlink_loop"
)

// Item 是一条空文件或空目录。
type Item struct {
	Path string `json:"path"`
	Kind string `json:"kind"`
}

// ScanError 是深层遍历中跳过的一项。
type ScanError struct {
	Path    string `json:"path"`
	Code    string `json:"code"`
	Message string `json:"message"`
}

// EmptyReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type EmptyReport struct {
	Roots      []string    `json:"roots"`
	MaxDepth   *int        `json:"max_depth"`
	Exclude    []string    `json:"exclude"`
	Follow     bool        `json:"follow"`
	EmptyFiles int         `json:"empty_files"`
	EmptyDirs  int         `json:"empty_dirs"`
	Items      []Item      `json:"items"`
	Errors     []ScanError `json:"errors"`

	VisitedFiles int      `json:"-"`
	VisitedDirs  int      `json:"-"`
	SkippedLinks int      `json:"-"`
	SkippedPaths []string `json:"-"`
}

// ScanRequest 是一次扫描的输入。文件系统是 I/O，本结构只携带参数。
type ScanRequest struct {
	Roots    []string
	Kinds    KindSet
	MaxDepth *int
	Exclude  []string
	Follow   bool
}

// Error 是 emptyx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次扫描的退出码、报告与顶层错误。
type Outcome struct {
	ExitCode int
	Report   *EmptyReport
	Err      *Error
}

func (o Outcome) Partial() bool {
	return o.Report != nil && len(o.Report.Errors) > 0
}

// NewReport 保证 items/errors 序列化为 [] 而非 null；未指定的 max_depth/exclude 保持 JSON null。
func NewReport(roots []string, maxDepth *int, exclude []string, follow bool) *EmptyReport {
	return &EmptyReport{
		Roots:    append([]string(nil), roots...),
		MaxDepth: maxDepth,
		Exclude:  exclude,
		Follow:   follow,
		Items:    []Item{},
		Errors:   []ScanError{},
	}
}

func FormatNotFound(path string) string {
	return fmt.Sprintf("%s: 路径不存在", path)
}

func FormatPermission(path string) string {
	return fmt.Sprintf("%s: 权限不足", path)
}

func FormatInvalidPath(path string) string {
	if path == "" {
		return "路径不能为空"
	}
	return fmt.Sprintf("%q: 路径无效", path)
}
