package core

import (
	"fmt"
	"path"
	"path/filepath"
	"strings"
)

// normalizeGlobSep 把路径分隔符统一为 '/'，再交给 path.Match。
// Windows 上相对路径常含 '\'，用户 pattern 却常写 '/'；不归一会静默不匹配。
func normalizeGlobSep(s string) string {
	return strings.ReplaceAll(s, `\`, "/")
}

// MatchExclude 对相对路径与裸文件名逐一做 glob 匹配，任一命中即排除（设计文档 §2.2.2）。
// 大小写敏感；pattern 与路径都先归一分隔符。纯函数，零 I/O。
func MatchExclude(relPath, name string, patterns []string) bool {
	rel := normalizeGlobSep(relPath)
	for _, pattern := range patterns {
		p := normalizeGlobSep(pattern)
		if ok, err := path.Match(p, rel); err == nil && ok {
			return true
		}
		if ok, err := path.Match(p, name); err == nil && ok {
			return true
		}
	}
	return false
}

// ValidateExclude 预检单个 --exclude 模式。空或 glob 语法非法 → invalid_exclude。纯函数，零 I/O。
func ValidateExclude(pattern string) *Error {
	if pattern == "" {
		return &Error{Code: CodeInvalidExclude, Message: "--exclude 模式不能为空"}
	}
	if _, err := path.Match(normalizeGlobSep(pattern), ""); err != nil {
		return &Error{Code: CodeInvalidExclude, Message: fmt.Sprintf("--exclude 模式语法无效: %s", pattern)}
	}
	return nil
}

// fileDepth 是普通文件相对扫描根的深度：归一为 '/' 后，分隔符个数（根下直接文件为 0）。
func fileDepth(root, file string) int {
	rel, err := filepath.Rel(root, file)
	if err != nil || rel == "." {
		return 0
	}
	rel = strings.Trim(normalizeGlobSep(rel), "/")
	if rel == "" {
		return 0
	}
	return strings.Count(rel, "/")
}

// filesInDirDepth 是该目录内直接子文件的深度。扫描根本身为 0；子目录 sub 内文件为 1。
func filesInDirDepth(root, dir string) int {
	rel, err := filepath.Rel(root, dir)
	if err != nil || rel == "." {
		return 0
	}
	rel = strings.Trim(normalizeGlobSep(rel), "/")
	if rel == "" {
		return 0
	}
	return strings.Count(rel, "/") + 1
}
