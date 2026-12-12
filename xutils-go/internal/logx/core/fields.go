package core

import (
	"encoding/json"
	"strings"
)

type fieldTest struct{ key, value string }
type fieldQuery struct {
	tests []fieldTest
	raw   []string
}

// WithFields 只在装配时切分键和值；重复条件与其他筛选取交集。
func WithFields(f Filter, raw []string) (Filter, *Error) {
	if len(raw) == 0 {
		return f, nil
	}
	// 每次装配都建立一份独立、只读的条件表。
	query := &fieldQuery{}
	if f.fields != nil {
		query.tests = append(query.tests, f.fields.tests...)
		query.raw = append(query.raw, f.fields.raw...)
	}
	for _, item := range raw {
		key, value, ok := strings.Cut(item, "=")
		if !ok || key == "" {
			return Filter{}, &Error{Code: CodeInvalidInput, Message: "--field 需要 KEY=VALUE，键不能为空"}
		}
		query.tests = append(query.tests, fieldTest{key, value})
		query.raw = append(query.raw, item)
	}
	f.fields = query
	return f, nil
}

// 在已有记录校验成功后只比较顶层标量。数字保留词法，不经浮点转换。
func matchFields(obj map[string]json.RawMessage, tests []fieldTest) bool {
	for _, test := range tests {
		raw := obj[test.key]
		if len(raw) == 0 {
			return false
		}
		var value string
		switch raw[0] {
		case '{', '[', 'n':
			return false
		case '"':
			if json.Unmarshal(raw, &value) != nil {
				return false
			}
		default:
			value = string(raw)
		}
		if value != test.value {
			return false
		}
	}
	return true
}

func (f Filter) matchEventFields(ev Event) bool {
	if !ev.Structured {
		return false
	}
	if ev.checkedFields == f.fields {
		return !ev.fieldMismatch
	}
	// 非同次查询的事件或从 gob 回放的事件没有可用的预判。
	var obj map[string]json.RawMessage
	return json.Unmarshal([]byte(ev.Raw), &obj) == nil && matchFields(obj, f.fields.tests)
}
