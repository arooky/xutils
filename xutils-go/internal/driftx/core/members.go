package core

import (
	"bytes"
	"encoding/json"
	"slices"
	"strings"
)

// 仅检查 JSON 对象的成员身份。字段绑定、类型和语义仍由标准解码器和各版本规则验证。
var membersByObject = map[string][]string{
	"$":          {"schema", "captured_at", "os", "arch", "hostname", "path_separator", "path", "tools", "env", "capture_scope", "env_states", "native_path"},
	"tools":      {"name", "found", "path", "version"},
	"env":        {"name", "set", "value"},
	"env_states": {"name", "state"},
}

// 普通 Unmarshal 对重名取后值，且结构体字段允许大小写别名。先检查解码后的名称，
// 包括转义名和 Unicode 简单折叠。v1 扩展字段照常忽略，但扩展对象内部也不能重复。
func checkMembers(raw []byte, strict bool) *Error {
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	return readMemberValue(dec, "$", strict)
}

func readMemberValue(dec *json.Decoder, context string, strict bool) *Error {
	token, err := dec.Token()
	if err != nil {
		return invalidSnapshot("快照不是合法 JSON")
	}
	// encoding/json 会把 null 静默绑定成字符串零值，不能把未记录的 PATH 项当成空目录。
	if strict && token == nil && context != "optionalToolField" {
		return invalidSnapshot("状态快照字段不能为 null")
	}
	delimiter, ok := token.(json.Delim)
	if !ok {
		return nil
	}
	switch delimiter {
	case '[':
		for dec.More() {
			if e := readMemberValue(dec, context, strict); e != nil {
				return e
			}
		}
	case '{':
		known := membersByObject[context]
		seen := make(map[string]struct{})
		for dec.More() {
			member, err := dec.Token()
			name, ok := member.(string)
			if err != nil || !ok {
				return invalidSnapshot("快照成员名无效")
			}
			if _, found := seen[name]; found {
				return invalidSnapshot("快照中存在重复 JSON 成员")
			}
			seen[name] = struct{}{}
			if !slices.Contains(known, name) {
				for _, key := range known {
					if strings.EqualFold(key, name) {
						return invalidSnapshot("快照字段大小写不符合约定")
					}
				}
				if strict {
					return invalidSnapshot("状态快照含未声明的字段")
				}
			}
			child := ""
			if context == "tools" && (name == "path" || name == "version") {
				child = "optionalToolField"
			}
			if context == "$" && (name == "tools" || name == "env" || name == "env_states") {
				child = name
			}
			if e := readMemberValue(dec, child, strict); e != nil {
				return e
			}
		}
	}
	if _, err = dec.Token(); err != nil {
		return invalidSnapshot("快照不是合法 JSON")
	}
	return nil
}
