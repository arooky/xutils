package core

import (
	"fmt"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

// CaptureConfig 控制采集范围与是否 spawn 版本旗标。
type CaptureConfig struct {
	Recorded     *Document // 非空时只查此 v2 基线的名单，不执行版本探测。
	NativePath   bool
	EnvStateOnly bool
	Diagnostics  *Diagnostics
	Scope        Scope
	ProbeVersion bool
	ExtraTools   []string // --tools-file 解析后的额外名；读盘是 I/O，本切片已是结果
	ExtraVars    []string
}

// Capture 读取探针所见的一小撮环境，产出快照文档。LookPath / 环境块 / 时钟都是 I/O。
func Capture(p Probe) *Document {
	doc, _ := CaptureEx(p, CaptureConfig{Scope: AllScope()})
	return doc
}

// CaptureWithScope 按 --scope 采集；未选中类为空数组且跳过对应 I/O。
func CaptureWithScope(p Probe, scope Scope) *Document {
	doc, _ := CaptureEx(p, CaptureConfig{Scope: scope})
	return doc
}

// CaptureEx 按配置采集。ProbeVersion 时对 found=true 的条目 spawn 版本旗标（I/O）。
func CaptureEx(p Probe, cfg CaptureConfig) (*Document, []string) {
	if p.LookupEnv == nil || p.LookPath == nil || p.Now == nil || p.Hostname == nil {
		panic("driftx: Probe 字段不能为 nil")
	}
	if cfg.Recorded != nil {
		cfg.ProbeVersion = false
		cfg.EnvStateOnly = true
	}
	if cfg.ProbeVersion && p.VersionOf == nil {
		panic("driftx: 探测版本时 VersionOf 不能为 nil")
	}
	sep := p.PathListSep
	if sep == 0 {
		if osIsWindows(p.GOOS) {
			sep = ';'
		} else {
			sep = ':'
		}
	}
	now := p.Now().UTC()
	doc := &Document{
		Schema:     SnapshotSchema,
		CapturedAt: now.Format(time.RFC3339),
		OS:         p.GOOS,
		Arch:       p.GOARCH,
		Hostname:   p.Hostname(),
		PathSep:    string(sep),
		Path:       []string{},
		Tools:      []ToolEntry{},
		Env:        []EnvEntry{},
	}
	var warnings []string
	scope := cfg.Scope
	if cfg.Diagnostics != nil {
		for _, s := range AllScope().Names() {
			if !slices.Contains(scope.Names(), s) {
				cfg.Diagnostics.add(CurrentSide, s, "", "not_collected", "本次范围未采集此项")
			}
		}
	}
	if scope.Path {
		raw, set := p.LookupEnv("PATH")
		if !set {
			cfg.Diagnostics.add(CurrentSide, ScopePath, "", "path_unset", "PATH 未设置")
		} else if raw == "" {
			cfg.Diagnostics.add(CurrentSide, ScopePath, "", "path_empty", "PATH 为空字符串")
		}
		if cfg.NativePath {
			doc.Path = filepath.SplitList(raw)
		} else {
			doc.Path = SplitPathList(raw, sep)
			if cfg.Diagnostics != nil && !slices.Equal(doc.Path, filepath.SplitList(raw)) {
				cfg.Diagnostics.add(CurrentSide, ScopePath, "", "legacy_path_loss", "默认拆分与原生规则不同，可用 --native-path 重新采集")
			}
		}
	}
	if scope.Tools {
		timeout := p.VersionTimeout
		if timeout <= 0 {
			timeout = DefaultVersionTimeout
		}
		var names []string
		if cfg.Recorded != nil {
			names = toolNames(cfg.Recorded.Tools)
		} else {
			names = MergeToolNames(ToolCatalog, cfg.ExtraTools)
		}
		doc.Tools = make([]ToolEntry, 0, len(names))
		for _, name := range names {
			if p.Context != nil && p.Context.Err() != nil {
				return nil, nil
			}
			resolved, err := p.LookPath(name)
			if err != nil || strings.TrimSpace(resolved) == "" {
				if msg := cfg.Diagnostics.lookup(name, err); msg != "" && cfg.Diagnostics == nil {
					warnings = append(warnings, fmt.Sprintf("%q %s", name, msg))
				}
				doc.Tools = append(doc.Tools, ToolEntry{Name: name, Found: false, Path: nil, Version: nil})
				continue
			}
			path := resolved
			entry := ToolEntry{Name: name, Found: true, Path: &path, Version: nil}
			if cfg.ProbeVersion {
				res := p.VersionOf(path, VersionArgs(name), timeout)
				if p.Context != nil && p.Context.Err() != nil {
					return nil, nil
				}
				if w := versionWarning(name, VersionArgs(name), timeout, res); w != "" {
					warnings = append(warnings, w)
					cfg.Diagnostics.versionFailure(name, res)
				}
				if res.Line != "" && !res.TimedOut && !res.NonZero && res.StartErr == "" {
					v := res.Line
					entry.Version = &v
				}
			} else {
				cfg.Diagnostics.add(CurrentSide, ScopeTools, name, "version_skipped", "未开启版本探测")
			}
			doc.Tools = append(doc.Tools, entry)
		}
	}
	if scope.Env {
		if p.Context != nil && p.Context.Err() != nil {
			return nil, nil
		}
		var names []string
		if cfg.Recorded != nil {
			names = cfg.Recorded.recordedNames()
		} else {
			names = MergeToolNames(EnvCatalog, cfg.ExtraVars)
		}
		if cfg.EnvStateOnly {
			doc.Schema = StateSchema
			if scope.Path {
				native := cfg.NativePath
				doc.NativePath = &native
			}
			doc.CaptureScope = scope.Names()
			doc.EnvStates = make([]EnvState, 0, len(names))
		} else {
			doc.Env = make([]EnvEntry, 0, len(names))
		}
		for _, name := range names {
			val, ok := p.LookupEnv(name)
			if cfg.EnvStateOnly {
				doc.EnvStates = append(doc.EnvStates, EnvState{Name: name, State: envState(val, ok)})
				continue
			}
			if !ok {
				doc.Env = append(doc.Env, EnvEntry{Name: name, Set: false, Value: nil})
				continue
			}
			v := val
			doc.Env = append(doc.Env, EnvEntry{Name: name, Set: true, Value: &v})
		}
	}
	return doc, warnings
}

// CheckUserPath 校验位置参数给出的快照路径（尚未碰磁盘）。
func CheckUserPath(raw string) *Error {
	p := strings.TrimSpace(raw)
	if p == "" || p == "-" {
		return &Error{Code: CodeInvalidPath, Message: "路径无效（空路径或 '-' 不是本版的 stdin）"}
	}
	if strings.ContainsRune(p, 0) {
		return &Error{Code: CodeInvalidPath, Message: "路径含 NUL"}
	}
	return nil
}

func invalidSnapshot(msg string) *Error {
	return &Error{Code: CodeInvalidSnapshot, Message: msg}
}

func notFound(path string) *Error {
	return &Error{Code: CodeNotFound, Message: fmt.Sprintf("找不到 %s", path)}
}

func permission(path string) *Error {
	return &Error{Code: CodePermissionDenied, Message: fmt.Sprintf("无权访问 %s", path)}
}

func notAFile(path string) *Error {
	return &Error{Code: CodeNotAFile, Message: fmt.Sprintf("%s 不是普通文件", path)}
}
