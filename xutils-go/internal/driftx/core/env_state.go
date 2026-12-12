package core

import (
	"bytes"
	"encoding/json"
	"slices"
	"strings"
	"unicode"
)

const (
	stateUnset    = "unset"
	stateEmpty    = "empty"
	stateNonempty = "nonempty"
)

func envState(value string, set bool) string {
	if !set {
		return stateUnset
	}
	if value == "" {
		return stateEmpty
	}
	return stateNonempty
}

// 校验 v2 时只返回固定诊断，不将错误记录或原值嵌入消息。
func validateStateDocument(doc *Document, fields map[string]json.RawMessage) *Error {
	scope, err := ParseScopeTokens(doc.CaptureScope)
	if fields["capture_scope"] == nil || err != nil || !scope.Env || !slices.Equal(doc.CaptureScope, scope.Names()) ||
		(!scope.Path && len(doc.Path) > 0) || (!scope.Tools && len(doc.Tools) > 0) {
		return invalidSnapshot("状态快照采集范围无效")
	}
	if fields["native_path"] != nil && (!scope.Path || doc.NativePath == nil) {
		return invalidSnapshot("状态快照的 PATH 模式无效")
	}
	var tools []map[string]json.RawMessage
	if json.Unmarshal(fields["tools"], &tools) != nil {
		return invalidSnapshot("工具清单无效")
	}
	seenTools := make(map[string]bool, len(tools))
	for i, t := range doc.Tools {
		found := tools[i]["found"]
		if t.Name == "" || strings.TrimSpace(t.Name) != t.Name || seenTools[t.Name] ||
			!(bytes.Equal(found, []byte("true")) || bytes.Equal(found, []byte("false"))) ||
			t.Found != (t.Path != nil) || t.Found && *t.Path == "" || !t.Found && t.Version != nil {
			return invalidSnapshot("状态快照含无效或重复的工具记录")
		}
		seenTools[t.Name] = true
	}
	var entries []map[string]json.RawMessage
	if len(doc.Env) != 0 || len(doc.EnvStates) == 0 || json.Unmarshal(fields["env_states"], &entries) != nil || len(entries) != len(doc.EnvStates) {
		return invalidSnapshot("状态快照必须仅含变量状态记录")
	}
	seen := make(map[string]bool, len(entries))
	for i, e := range doc.EnvStates {
		row := entries[i]
		if len(row) != 2 || row["name"] == nil || row["state"] == nil ||
			!validVarName(e.Name) || strings.EqualFold(e.Name, "PATH") || seen[e.Name] ||
			(e.State != stateUnset && e.State != stateEmpty && e.State != stateNonempty) {
			return invalidSnapshot("状态快照的变量名称、状态或字段无效")
		}
		seen[e.Name] = true
	}
	return nil
}

// ValidateStateSource 拒绝无法确定唯一状态的旧记录，先于现场采集执行。
func (d *Document) ValidateStateSource() *Error {
	seen := make(map[string]bool, len(d.Env))
	for _, e := range d.Env {
		if e.Set != (e.Value != nil) || !validVarName(e.Name) || seen[e.Name] {
			return invalidSnapshot("旧快照中的变量无法确定唯一状态")
		}
		seen[e.Name] = true
	}
	return nil
}

// 复用已有 diffEnv 的精确名称、有序并集与变更分类。已记录 unset 不等于名单缺项。
func (d *Document) stateRecords() []EnvEntry {
	records := make([]EnvEntry, 0, len(d.Env)+len(d.EnvStates))
	for _, e := range d.Env {
		state := envState(deref(e.Value), e.Set)
		records = append(records, EnvEntry{Name: e.Name, Set: true, Value: &state})
	}
	for _, e := range d.EnvStates {
		records = append(records, EnvEntry{Name: e.Name, Set: true, Value: &e.State})
	}
	return records
}

func (d *Document) recordedNames() []string {
	if d.Schema != StateSchema {
		return envNames(d.Env)
	}
	names := make([]string, 0, len(d.EnvStates))
	for _, e := range d.EnvStates {
		names = append(names, e.Name)
	}
	return names
}

// v1 空数组只能说明没有记录，不能证明采集过。
func (d *Document) hasRecords(scope string) bool {
	if d.Schema == StateSchema {
		return slices.Contains(d.CaptureScope, scope)
	}
	switch scope {
	case ScopePath:
		return len(d.Path) > 0
	case ScopeTools:
		return len(d.Tools) > 0
	default:
		return len(d.Env)+len(d.EnvStates) > 0
	}
}

func (r *DiffReport) compareCoverage(left, right *Document) {
	for _, name := range r.Scope {
		leftHas, rightHas := left.hasRecords(name), right.hasRecords(name)
		if !leftHas || !rightHas {
			r.ScopeGaps = append(r.ScopeGaps, name)
		}
		if leftHas != rightHas {
			r.ScopeMismatch = append(r.ScopeMismatch, name)
		}
	}
}

// SnapshotScope 只复用已通过校验的 v2 元数据，不将未受信任的工具路径交给系统查找。
func (d *Document) SnapshotScope() (Scope, *Error) {
	if d.Schema != StateSchema {
		return Scope{}, invalidSnapshot("v1 未记录采集范围，请显式指定 --scope 或重新生成状态快照")
	}
	for _, t := range d.Tools {
		if t.Name == "." || t.Name == ".." || strings.ContainsAny(t.Name, "/\\:") || strings.IndexFunc(t.Name, unicode.IsControl) >= 0 {
			return Scope{}, invalidSnapshot("复用清单时工具必须为名称，不能包含路径或控制字符")
		}
	}
	return ParseScopeTokens(d.CaptureScope)
}

// 复用模式不探测版本，也不把“未探测”与已记录版本的差别误报成版本变化。
func (d *Document) LocationOnly() *Document {
	copyDoc := *d
	copyDoc.Tools = slices.Clone(d.Tools)
	for i := range copyDoc.Tools {
		copyDoc.Tools[i].Version = nil
	}
	return &copyDoc
}
