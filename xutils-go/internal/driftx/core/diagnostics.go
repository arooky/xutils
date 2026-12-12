package core

import (
	"errors"
	"os"
	"os/exec"
)

// Diagnostics 只随显式请求进入结果，不写入 v1 快照。
type Diagnostics struct {
	NativePath bool   `json:"native_path"`
	Notes      []Note `json:"notes"`
}

type Note struct {
	Side    string `json:"side"`
	Scope   string `json:"scope"`
	Name    string `json:"name,omitempty"`
	Code    string `json:"code"`
	Message string `json:"message"`
}

func (d *Diagnostics) add(side, scope, name, code, message string) {
	if d != nil {
		d.Notes = append(d.Notes, Note{Side: side, Scope: scope, Name: name, Code: code, Message: message})
	}
}

func (d *Diagnostics) lookup(name string, err error) string {
	switch {
	case errors.Is(err, exec.ErrNotFound), errors.Is(err, os.ErrNotExist):
		d.add(CurrentSide, ScopeTools, name, "lookup_miss", "当前查找未命中，不能确认是否已安装")
	case errors.Is(err, exec.ErrDot), errors.Is(err, os.ErrPermission):
		const msg = "查找受当前目录策略或权限限制，工具位置未知"
		d.add(CurrentSide, ScopeTools, name, "lookup_restricted", msg)
		return msg
	default:
		d.add(CurrentSide, ScopeTools, name, "lookup_failed", "查找失败，工具位置未知")
	}
	return ""
}

func (d *Diagnostics) versionFailure(name string, res VersionProbeResult) {
	code, msg := "version_empty", "版本探测未输出首行"
	switch {
	case res.TimedOut:
		code, msg = "version_timeout", "版本探测超时"
	case res.NonZero:
		code, msg = "version_nonzero", "版本探测非零退出"
	case res.StartErr != "":
		code, msg = "version_start_failed", "版本探测启动失败"
	}
	d.add(CurrentSide, ScopeTools, name, code, msg)
}

// Compare 只检查已有文档的记录，不根据基线追加查询。空数组没有采集范围信息。
func (d *Diagnostics) Compare(left, right *Document, scope Scope, live bool) {
	if d == nil {
		return
	}
	l, r := "left", "right"
	if live {
		l, r = "baseline", CurrentSide
	}
	d.document(l, left, scope)
	if !live {
		d.document(r, right, scope)
	}
	if scope.Tools {
		d.missing(l, r, ScopeTools, toolNames(left.Tools), toolNames(right.Tools))
	}
	if scope.Env {
		d.missing(l, r, ScopeEnv, left.recordedNames(), right.recordedNames())
	}
}

func (d *Diagnostics) document(side string, doc *Document, scope Scope) {
	if doc.Schema == StateSchema {
		d.add(side, "snapshot", "", "conditions_unknown", "v2 已记录采集范围，历史版本探测条件仍需核对")
		if scope.Path && doc.hasRecords(ScopePath) && doc.NativePath == nil {
			d.add(side, ScopePath, "", "path_mode_unknown", "旧状态快照未记录 PATH 模式，复用时按默认规则拆分")
		}
	} else {
		d.add(side, "snapshot", "", "conditions_unknown", "v1 未记录范围、清单、路径模式和探测开关，请核对采集条件")
	}
	for _, s := range scope.Names() {
		if doc.Schema == StateSchema && !doc.hasRecords(s) {
			d.add(side, s, "", "not_collected", "快照未采集此项")
		} else if !doc.hasRecords(s) {
			d.add(side, s, "", "empty_unknown", "记录为空，不能确认是否采集")
		}
	}
	if scope.Tools {
		for _, tool := range doc.Tools {
			if !tool.Found || tool.Path == nil || *tool.Path == "" {
				d.add(side, ScopeTools, tool.Name, "lookup_unknown", "无可用路径记录，不能确认是否已安装")
			} else if tool.Version == nil {
				d.add(side, ScopeTools, tool.Name, "version_unknown", "未记录版本，不能确认是否探测或探测失败")
			}
		}
	}
}

func (d *Diagnostics) missing(l, r, scope string, left, right []string) {
	present := map[string]bool{}
	for _, name := range right {
		present[name] = true
	}
	for _, name := range left {
		if !present[name] {
			if r == CurrentSide {
				d.add(r, scope, name, "not_collected", "本次名单未采集该名称")
			} else {
				d.add(r, scope, name, "entry_unknown", "快照未记录该名称，不能判定不存在")
			}
		}
	}
	clear(present)
	for _, name := range left {
		present[name] = true
	}
	for _, name := range right {
		if !present[name] {
			d.add(l, scope, name, "entry_unknown", "快照未记录该名称，不能判定不存在")
		}
	}
}
