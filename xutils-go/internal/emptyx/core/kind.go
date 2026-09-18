package core

import (
	"fmt"
	"strings"
)

// KindSet 是 --kind 选中的空项种类（设计文档 §2.1.1）。
type KindSet struct {
	File bool
	Dir  bool
}

// AllKinds 是缺省：file 与 dir 都开（与 v0.1 列出行为兼容）。
func AllKinds() KindSet {
	return KindSet{File: true, Dir: true}
}

// Allows 判定该 kind 是否应写入 items。
func (k KindSet) Allows(kind string) bool {
	switch kind {
	case KindFile:
		return k.File
	case KindDir:
		return k.Dir
	default:
		return false
	}
}

func (k KindSet) empty() bool {
	return !k.File && !k.Dir
}

// ParseKindTokens 解析 --kind 原始值：可重复、逗号分隔、空白忽略。
// raw 为 nil 或长度为 0 → 全开。未知 token 或解析后为空 → usage_error。
func ParseKindTokens(raw []string) (KindSet, *Error) {
	if len(raw) == 0 {
		return AllKinds(), nil
	}
	var k KindSet
	saw := false
	for _, item := range raw {
		for _, tok := range strings.Split(item, ",") {
			tok = strings.TrimSpace(tok)
			if tok == "" {
				continue
			}
			saw = true
			switch tok {
			case KindFile:
				k.File = true
			case KindDir:
				k.Dir = true
			default:
				return KindSet{}, &Error{
					Code:    CodeUsageError,
					Message: fmt.Sprintf("未知 --kind 取值 %q（需要 file / dir）", tok),
				}
			}
		}
	}
	if !saw || k.empty() {
		return KindSet{}, &Error{
			Code:    CodeUsageError,
			Message: "--kind 不能为空（需要 file / dir）",
		}
	}
	return k, nil
}
