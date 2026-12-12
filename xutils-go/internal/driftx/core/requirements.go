package core

import (
	"bytes"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"regexp"
	"slices"
	"strings"
	"unicode"
	"unicode/utf8"
)

const (
	CodeInvalidRequirements = "invalid_requirements"
	CodeRequirementsNotMet  = "requirements_not_met"
	maxRequirementsBytes    = 1 << 20
	maxRequirements         = 4096
)

type requirement struct {
	kind, name, expected string
	index                int
}

var requirementTool = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9_.+-]*$`)

func invalidRules(message string) *Error {
	return &Error{Code: CodeInvalidRequirements, Message: message}
}

func readRequirements(path string, windows bool) ([]requirement, *Error) {
	if e := CheckUserPath(path); e != nil {
		return nil, e
	}
	if e := rejectDir(path); e != nil {
		return nil, e
	}
	f, err := openRegularFile(path, os.O_RDONLY)
	if err != nil {
		return nil, mapFSError(path, err, false)
	}
	raw, err := io.ReadAll(io.LimitReader(f, maxRequirementsBytes+1))
	closeErr := f.Close()
	if err != nil || closeErr != nil {
		return nil, invalidRules("无法完整读取项目环境要求文件")
	}
	return parseRequirements(raw, windows)
}

// 逐对象校验成员名，防止结构体绑定时大小写别名或重复键覆盖。
func ruleObject(raw []byte, allowed ...string) (map[string]json.RawMessage, bool) {
	d := json.NewDecoder(bytes.NewReader(raw))
	if t, e := d.Token(); e != nil || t != json.Delim('{') {
		return nil, false
	}
	obj := make(map[string]json.RawMessage)
	for d.More() {
		t, e := d.Token()
		key, ok := t.(string)
		if e != nil || !ok || !slices.Contains(allowed, key) || obj[key] != nil {
			return nil, false
		}
		var v json.RawMessage
		if d.Decode(&v) != nil || bytes.Equal(v, []byte("null")) {
			return nil, false
		}
		obj[key] = v
	}
	if t, e := d.Token(); e != nil || t != json.Delim('}') {
		return nil, false
	}
	if _, e := d.Token(); e != io.EOF {
		return nil, false
	}
	return obj, true
}

func parseRequirements(raw []byte, windows bool) ([]requirement, *Error) {
	if len(raw) > maxRequirementsBytes || !utf8.Valid(raw) {
		return nil, invalidRules("项目要求必须为不超过 1 MiB 的 UTF-8 JSON 文件")
	}
	obj, ok := ruleObject(bytes.TrimPrefix(raw, []byte{0xef, 0xbb, 0xbf}), "schema", "tools", "env", "path")
	var schema string
	if !ok || json.Unmarshal(obj["schema"], &schema) != nil || schema != "driftx.requirements.v1" {
		return nil, invalidRules("需要单个 driftx.requirements.v1 对象，请检查格式、字段名与重复字段")
	}
	var rules []requirement
	for _, section := range []string{"tools", "env", "path"} {
		if obj[section] == nil {
			continue
		}
		var rows []json.RawMessage
		if json.Unmarshal(obj[section], &rows) != nil {
			return nil, invalidRules(section + " 必须是数组")
		}
		if len(rows)+len(rules) > maxRequirements {
			return nil, invalidRules("项目要求合计不得超过 4096 项")
		}
		seen := make(map[string]bool)
		for i, row := range rows {
			rule, ok := parseRule(section, row)
			key := rule.name
			if section == "path" {
				key = normalizePathEntry(key, windows, true)
			} else if windows {
				key = strings.ToLower(key)
			}
			if !ok || seen[key] {
				return nil, invalidRules(fmt.Sprintf("%s 第 %d 项无效或重复，请检查名称、类型、状态和版本限制", section, i+1))
			}
			seen[key] = true
			rule.index = i + 1
			rules = append(rules, rule)
		}
	}
	if len(rules) == 0 {
		return nil, invalidRules("请至少指定一项工具、变量或 PATH 要求")
	}
	return rules, nil
}

func parseRule(section string, row json.RawMessage) (requirement, bool) {
	r := requirement{kind: section}
	key, condition := "name", "state"
	switch section {
	case "tools":
		r.kind = "tool"
		condition = "version"
	case "path":
		key = "entry"
	}
	obj, ok := ruleObject(row, key, condition)
	if !ok || json.Unmarshal(obj[key], &r.name) != nil {
		return r, false
	}
	if section == "tools" {
		if !requirementTool.MatchString(r.name) {
			return r, false
		}
		if obj[condition] == nil {
			return r, true
		}
		if !slices.Contains(ToolCatalog, r.name) {
			return r, false
		}
	}
	if json.Unmarshal(obj[condition], &r.expected) != nil {
		return r, false
	}
	switch section {
	case "tools":
		return r, r.expected != "" && strings.TrimSpace(r.expected) == r.expected && strings.IndexFunc(r.expected, unicode.IsControl) < 0
	case "env":
		return r, validVarName(r.name) && !strings.EqualFold(r.name, "PATH") && (r.expected == stateUnset || r.expected == stateEmpty || r.expected == stateNonempty)
	default:
		return r, !strings.ContainsRune(r.name, 0) && (r.expected == "present" || r.expected == "absent")
	}
}
