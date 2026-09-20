package core

import (
	"fmt"
	"path"
	"strings"
)

// slashSep 把路径分隔符统一为 '/'，再交给 path.Match。
// Windows 相对路径常含 '\'，用户 glob 却常写 '/'；不归一会静默不匹配。
func slashSep(s string) string {
	return strings.ReplaceAll(s, `\`, "/")
}

// MatchExclude 对相对路径与裸文件名各做一次 glob 匹配，任一命中即排除。
// 大小写敏感；pattern 与路径都先归一分隔符。纯函数，零 I/O。
func MatchExclude(relPath, name string, patterns []string) bool {
	rel := slashSep(relPath)
	for _, pattern := range patterns {
		p := slashSep(pattern)
		if ok, err := path.Match(p, rel); err == nil && ok {
			return true
		}
		if name != "" {
			if ok, err := path.Match(p, name); err == nil && ok {
				return true
			}
		}
	}
	return false
}

// ValidateExclude 预检单个 --exclude 模式。空或 glob 语法非法 → invalid_input。纯函数，零 I/O。
func ValidateExclude(pattern string) *Error {
	if pattern == "" {
		return &Error{Code: CodeInvalidInput, Message: "--exclude 模式不能为空"}
	}
	if _, err := path.Match(slashSep(pattern), ""); err != nil {
		return &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("--exclude 模式语法无效: %s", pattern)}
	}
	return nil
}

func excludeOrNil(patterns []string) []string {
	if len(patterns) == 0 {
		return nil
	}
	out := make([]string, len(patterns))
	copy(out, patterns)
	return out
}
