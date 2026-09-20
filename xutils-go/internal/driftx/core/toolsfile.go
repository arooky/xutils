package core

import (
	"bytes"
	"os"
	"strings"
	"unicode/utf8"
)

// MergeToolNames 冻结清单在前，额外名按出现顺序追加；字符串相等则跳过。纯函数。
func MergeToolNames(frozen, extra []string) []string {
	seen := make(map[string]struct{}, len(frozen)+len(extra))
	out := make([]string, 0, len(frozen)+len(extra))
	for _, src := range [][]string{frozen, extra} {
		for _, n := range src {
			if n == "" {
				continue
			}
			if _, ok := seen[n]; ok {
				continue
			}
			seen[n] = struct{}{}
			out = append(out, n)
		}
	}
	return out
}

// ParseToolsFile 解析 tools-file 字节：空行与 # 整行注释跳过。纯函数（不碰盘）。
func ParseToolsFile(raw []byte) ([]string, *Error) {
	raw = bytes.TrimPrefix(raw, []byte{0xEF, 0xBB, 0xBF})
	if !utf8.Valid(raw) {
		return nil, &Error{Code: CodeInvalidPath, Message: "tools-file 不是合法 UTF-8"}
	}
	text := string(raw)
	text = strings.ReplaceAll(text, "\r\n", "\n")
	text = strings.ReplaceAll(text, "\r", "\n")
	var names []string
	for _, line := range strings.Split(text, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		names = append(names, line)
	}
	return names, nil
}

// ReadToolsFile 从磁盘读额外工具名。这是 I/O。
func ReadToolsFile(path string) ([]string, *Error) {
	if err := CheckUserPath(path); err != nil {
		return nil, err
	}
	if e := rejectDir(path); e != nil {
		return nil, e
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, mapFSError(path, err, false)
	}
	return ParseToolsFile(raw)
}
