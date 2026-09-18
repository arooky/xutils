package core

import (
	"fmt"
	"path"
	"path/filepath"
	"strings"
)

// slashSep 把路径分隔符统一为 '/'，再交给 path.Match。
// Windows 相对路径常含 '\'，用户 glob 却常写 '/'；不归一会静默不匹配。
func slashSep(s string) string {
	return strings.ReplaceAll(s, `\`, "/")
}

// MatchExclude 对相对路径与裸文件名各做一次 glob 匹配，任一命中即排除（设计文档 §2.2.2）。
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

// ValidateExclude 预检单个 --exclude 模式。空或 glob 语法非法 → invalid_exclude。纯函数，零 I/O。
func ValidateExclude(pattern string) *Error {
	if pattern == "" {
		return &Error{Code: CodeInvalidExclude, Message: "--exclude 模式不能为空"}
	}
	if _, err := path.Match(slashSep(pattern), ""); err != nil {
		return &Error{Code: CodeInvalidExclude, Message: fmt.Sprintf("--exclude 模式语法无效: %s", pattern)}
	}
	return nil
}

// ParseMaxDepth 校验 `--max-depth`：0 合法（仅顶层），负值非法。纯函数，零 I/O。
func ParseMaxDepth(n int) *Error {
	if n < 0 {
		return &Error{Code: CodeInvalidMaxDepth, Message: fmt.Sprintf("--max-depth 不能为负值：%d", n)}
	}
	return nil
}

// nodeDepth 是节点相对扫描根的深度：归一为 '/' 后的分隔符个数（根下直接子项为 0）。
func nodeDepth(root, p string) int {
	rel, err := filepath.Rel(root, p)
	if err != nil || rel == "." {
		return 0
	}
	rel = strings.Trim(slashSep(rel), "/")
	if rel == "" {
		return 0
	}
	return strings.Count(rel, "/")
}

// childDepth 是该目录内直接子项的深度。扫描根本身为 0；子目录 sub 内条目为 1。
func childDepth(root, dir string) int {
	rel, err := filepath.Rel(root, dir)
	if err != nil || rel == "." {
		return 0
	}
	rel = strings.Trim(slashSep(rel), "/")
	if rel == "" {
		return 0
	}
	return strings.Count(rel, "/") + 1
}
