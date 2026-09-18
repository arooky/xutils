package core

import (
	"fmt"
	"strings"
)

const (
	ScopePath  = "path"
	ScopeTools = "tools"
	ScopeEnv   = "env"
)

// Scope 是 snapshot/diff 的采集与比较范围（设计文档 §2.1.1）。
type Scope struct {
	Path  bool
	Tools bool
	Env   bool
}

// AllScope 是缺省：三者全开（与 v0.1 快照形状兼容）。
func AllScope() Scope {
	return Scope{Path: true, Tools: true, Env: true}
}

// Names 返回规范顺序的 token 列表：path、tools、env。
func (s Scope) Names() []string {
	out := make([]string, 0, 3)
	if s.Path {
		out = append(out, ScopePath)
	}
	if s.Tools {
		out = append(out, ScopeTools)
	}
	if s.Env {
		out = append(out, ScopeEnv)
	}
	return out
}

func (s Scope) empty() bool {
	return !s.Path && !s.Tools && !s.Env
}

// ParseScopeTokens 解析 --scope 原始值：可重复、逗号分隔、空白忽略。
// raw 为 nil 或长度为 0 → 全开。未知 token 或解析后为空 → usage_error。
func ParseScopeTokens(raw []string) (Scope, *Error) {
	if len(raw) == 0 {
		return AllScope(), nil
	}
	var s Scope
	saw := false
	for _, item := range raw {
		for _, tok := range strings.Split(item, ",") {
			tok = strings.TrimSpace(tok)
			if tok == "" {
				continue
			}
			saw = true
			switch tok {
			case ScopePath:
				s.Path = true
			case ScopeTools:
				s.Tools = true
			case ScopeEnv:
				s.Env = true
			default:
				return Scope{}, &Error{
					Code:    CodeUsageError,
					Message: fmt.Sprintf("未知 --scope 取值 %q（需要 path / tools / env）", tok),
				}
			}
		}
	}
	if !saw || s.empty() {
		return Scope{}, &Error{
			Code:    CodeUsageError,
			Message: "--scope 不能为空（需要 path / tools / env）",
		}
	}
	return s, nil
}
