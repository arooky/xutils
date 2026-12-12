// Package core 是 recentx 的核心层：只读遍历、mtime 选择与 RecentReport 数据模型。
//
// 独立于 sizex 的 internal/core 与 emptyx 的 internal/emptyx/core。禁止依赖 cli/output。
package core

import (
	"fmt"
	"time"
)

const (
	ToolName    = "recentx"
	Version     = "0.7.0"
	CommandName = "recentx"
	MaxTop      = 10000
	TimeMtime   = "mtime"
	TimeAtime   = "atime"
	TimeCtime   = "ctime"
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
	CodeNotFound         = "not_found"
	CodePermissionDenied = "permission_denied"
	CodePartialFailure   = "partial_failure"
	CodeIOError          = "io_error"
	CodeUsageError       = "usage_error"
	CodeInvalidInput     = "invalid_input"
	CodeInvalidWithin    = "invalid_within"
	CodeInvalidTop       = "invalid_top"
	CodeInvalidMaxDepth  = "invalid_max_depth"
	CodeInvalidExclude   = "invalid_exclude"
	CodeInvalidGroupBy   = "invalid_group_by"
	CodeNotADirectory    = "not_a_directory"
)

// FileEntry 是一条选出的普通文件。Mtime/Atime/Ctime 是 I/O 读到的原始时间。
type FileEntry struct {
	Path        string    `json:"path"`
	Mtime       time.Time `json:"-"`
	Atime       time.Time `json:"-"`
	Ctime       time.Time `json:"-"`
	Stamp       string    `json:"mtime"`
	AtimeStamp  string    `json:"atime,omitempty"`
	CtimeStamp  string    `json:"ctime,omitempty"`
	ChosenStamp string    `json:"-"`
}

// TimeOf 返回选用字段对应的原始时间；未知或空字段按 mtime。
func (f FileEntry) TimeOf(field string) time.Time {
	switch field {
	case TimeAtime:
		return f.Atime
	case TimeCtime:
		return f.Ctime
	default:
		return f.Mtime
	}
}

// FileGroup 是分组后的一块（设计文档 §2.2.3）。
// 目录组只填 Dir；扩展名组只填 Extension（无扩展名是指向 "" 的指针，以便 JSON 写出空字符串）。
type FileGroup struct {
	Dir       string      `json:"dir,omitempty"`
	Extension *string     `json:"extension,omitempty"`
	Count     int         `json:"count"`
	Files     []FileEntry `json:"files"`
}

// ScanError 是深层遍历中跳过的一项。
type ScanError struct {
	Path    string `json:"path"`
	Code    string `json:"code"`
	Message string `json:"message"`
}

// RecentReport 是 envelope.result（设计文档 §4.2），人类轨与 JSON 轨同源。
type RecentReport struct {
	Since     *time.Time  `json:"since,omitempty"`
	Until     *time.Time  `json:"until,omitempty"`
	Root      string      `json:"root"`
	Within    *string     `json:"within"`
	Top       *int        `json:"top"`
	MaxDepth  *int        `json:"max_depth"`
	Exclude   []string    `json:"exclude"`
	Group     bool        `json:"group"`
	GroupBy   string      `json:"group_by,omitempty"`
	TimeField string      `json:"time_field"`
	Count     int         `json:"count"`
	Files     []FileEntry `json:"files"`
	Groups    []FileGroup `json:"groups"`
	Errors    []ScanError `json:"errors"`

	VisitedFiles int      `json:"-"`
	VisitedDirs  int      `json:"-"`
	SkippedLinks int      `json:"-"`
	SkippedPaths []string `json:"-"`
}

// Error 是 recentx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// Outcome 是一次扫描的退出码、报告与顶层错误。
type Outcome struct {
	ExitCode int
	Report   *RecentReport
	Err      *Error
}

// ScanRequest 是一次扫描的输入。Now 为零值时由 Scan 取 time.Now()。
type ScanRequest struct {
	Root            string
	Within          *string
	Bounds          Bounds
	WithinDur       time.Duration
	Top             *int
	MaxDepth        *int
	Exclude         []string
	Group           bool
	GroupBy         string
	ExplicitGroupBy bool
	TimeField       string
	Now             time.Time
}

// NewReport 保证 files/errors 序列化为 [] 而非 null；未指定的 max_depth/exclude 保持 JSON null。
func NewReport(root string, within *string, top *int, maxDepth *int, exclude []string) *RecentReport {
	return &RecentReport{
		Root:      root,
		Within:    within,
		Top:       top,
		MaxDepth:  maxDepth,
		Exclude:   exclude,
		TimeField: TimeMtime,
		Files:     []FileEntry{},
		Errors:    []ScanError{},
	}
}

// FormatMtime 把 mtime 格式化为 UTC RFC3339Nano（设计文档 §4.2）。
func FormatMtime(t time.Time) string {
	return t.UTC().Format(time.RFC3339Nano)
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

func FormatNotADirectory(path string) string {
	return fmt.Sprintf("%s: 不是目录", path)
}
