// Package core 是 driftx 的核心层：快照采集、结构化 diff 与数据模型。
//
// 独立于 sizex 的 internal/core 与 urlx 的 internal/urlx/core。禁止依赖 cli/output。
package core

const (
	ToolName = "driftx"
	Version  = "0.12.0"
)

// CurrentSide 是 check 比较里右侧的逻辑标识，不是磁盘路径。
const CurrentSide = "current"

const SnapshotSchema = "driftx.snapshot.v1"
const StateSchema = "driftx.snapshot.v2"

const (
	ExitOK           = 0
	ExitDiffer       = 1
	ExitUsage        = 2
	ExitInvalidInput = 3
	ExitNotFound     = 4
	ExitPermission   = 5
)

const (
	CodeUsageError       = "usage_error"
	CodeInvalidPath      = "invalid_path"
	CodeSnapshotConflict = "snapshot_conflict"
	CodeNotAFile         = "not_a_file"
	CodeInvalidSnapshot  = "invalid_snapshot"
	CodeNotFound         = "not_found"
	CodePermissionDenied = "permission_denied"
	CodeNotIdentical     = "not_identical"
)

const (
	ChangeOnlyLeft  = "only_left"
	ChangeOnlyRight = "only_right"
	ChangeChanged   = "changed"
)

// Error 是 driftx 自身的结构化错误。
type Error struct {
	Code    string
	Message string
}

func (e *Error) Error() string { return e.Message }

// ToolEntry 是快照中的一条工具 which（及可选版本首行）。
type ToolEntry struct {
	Name    string  `json:"name"`
	Found   bool    `json:"found"`
	Path    *string `json:"path"`
	Version *string `json:"version"`
}

// EnvEntry 是快照中的一条环境变量。
type EnvEntry struct {
	Name  string  `json:"name"`
	Set   bool    `json:"set"`
	Value *string `json:"value"`
}

// EnvState 只保存变量名和三态，无法承载原始值。
type EnvState struct {
	Name  string `json:"name"`
	State string `json:"state"`
}

// Document 是磁盘上的快照文档（设计文档 §4.5），不含 CLI envelope。
type Document struct {
	NativePath   *bool       `json:"native_path,omitempty"`
	Schema       string      `json:"schema"`
	CapturedAt   string      `json:"captured_at"`
	OS           string      `json:"os"`
	Arch         string      `json:"arch"`
	Hostname     string      `json:"hostname"`
	PathSep      string      `json:"path_separator"`
	Path         []string    `json:"path"`
	Tools        []ToolEntry `json:"tools"`
	Env          []EnvEntry  `json:"env"`
	CaptureScope []string    `json:"capture_scope,omitempty"`
	EnvStates    []EnvState  `json:"env_states,omitempty"`
}

// SnapshotReport 是 snapshot 子命令的 envelope.result。
type SnapshotReport struct {
	Diagnostics *Diagnostics `json:"diagnostics,omitempty"`
	File        string       `json:"file"`
	Written     bool         `json:"written"`
	DryRun      bool         `json:"dry_run"`
	Scope       []string     `json:"scope"`
	PathCount   int          `json:"path_count"`
	ToolsFound  int          `json:"tools_found"`
	ToolsTotal  int          `json:"tools_total"`
	EnvSet      int          `json:"env_set"`
	EnvTotal    int          `json:"env_total"`
	Snapshot    *Document    `json:"snapshot"`
	Warnings    []string     `json:"-"`
}

// PathDiff 是 PATH 条目的结构化差异。
type PathDiff struct {
	Equal     bool     `json:"equal"`
	Reordered bool     `json:"reordered"`
	Removed   []string `json:"removed"`
	Added     []string `json:"added"`
}

// FieldChange 是工具或环境变量的一项差异。
type FieldChange struct {
	Name   string  `json:"name"`
	Change string  `json:"change"`
	Left   *string `json:"left"`
	Right  *string `json:"right"`
}

// DiffReport 是 diff 子命令的 envelope.result。
type DiffReport struct {
	Diagnostics   *Diagnostics  `json:"diagnostics,omitempty"`
	Left          string        `json:"left"`
	Right         string        `json:"right"`
	Identical     bool          `json:"identical"`
	Scope         []string      `json:"scope"`
	OSChanged     bool          `json:"os_changed"`
	ArchChanged   bool          `json:"arch_changed"`
	Path          PathDiff      `json:"path"`
	Tools         []FieldChange `json:"tools"`
	Env           []FieldChange `json:"env"`
	EnvComparison string        `json:"env_comparison,omitempty"`
	ScopeGaps     []string      `json:"scope_gaps,omitempty"`
	ScopeMismatch []string      `json:"scope_mismatch,omitempty"`
}

// CheckReport 是 check 子命令的 envelope.result。
// Diff.Right 为 CurrentSide，不把内存采集伪装成文件路径。
type CheckReport struct {
	UseSnapshotScope bool         `json:"use_snapshot_scope,omitempty"`
	ToolsComparison  string       `json:"tools_comparison,omitempty"`
	Diagnostics      *Diagnostics `json:"diagnostics,omitempty"`
	Baseline         string       `json:"baseline"`
	Scope            []string     `json:"scope"`
	ProbeVersion     bool         `json:"probe_version"`
	CapturedAt       string       `json:"captured_at"`
	Diff             *DiffReport  `json:"diff"`
	Warnings         []string     `json:"-"`
}

// Outcome 是一次命令的退出码、报告与顶层错误。
type Outcome struct {
	ExitCode int
	Command  string
	Snapshot *SnapshotReport
	Diff     *DiffReport
	Check    *CheckReport
	Verify   *VerifyReport
	Err      *Error
}

// Result 返回写入 envelope.result 的对象。
func (o Outcome) Result() any {
	if o.Verify != nil {
		return o.Verify
	}
	if o.Check != nil {
		return o.Check
	}
	if o.Snapshot != nil {
		return o.Snapshot
	}
	if o.Diff != nil {
		return o.Diff
	}
	return nil
}

func NewSnapshotReport(file string, dryRun bool, doc *Document, scope Scope) *SnapshotReport {
	r := &SnapshotReport{
		File:     file,
		Written:  false,
		DryRun:   dryRun,
		Scope:    scope.Names(),
		Snapshot: doc,
	}
	if doc != nil {
		r.PathCount = len(doc.Path)
		r.ToolsTotal = len(doc.Tools)
		r.EnvTotal = len(doc.Env) + len(doc.EnvStates)
		for _, e := range doc.EnvStates {
			if e.State != stateUnset {
				r.EnvSet++
			}
		}
		for _, t := range doc.Tools {
			if t.Found {
				r.ToolsFound++
			}
		}
		for _, e := range doc.Env {
			if e.Set {
				r.EnvSet++
			}
		}
	}
	return r
}
