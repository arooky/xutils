package core

import (
	"context"
	"fmt"
)

// NameMatches 对齐 pidofx v0.1 名字规则（纯函数，无 I/O）。
// Windows：ASCII 大小写不敏感，可省略 .exe；Linux/其它：精确 comm，大小写敏感。
func NameMatches(processName, query string, windowsNames bool) bool {
	if windowsNames {
		return asciiLower(stripExeSuffix(processName)) == asciiLower(stripExeSuffix(query))
	}
	return processName == query
}

func asciiLower(s string) string {
	b := []byte(s)
	for i, c := range b {
		if c >= 'A' && c <= 'Z' {
			b[i] = c - 'A' + 'a'
		}
	}
	return string(b)
}

func stripExeSuffix(s string) string {
	if len(s) >= 4 && asciiLower(s[len(s)-4:]) == ".exe" {
		return s[:len(s)-4]
	}
	return s
}

// probeName 缺省等到至少有一个匹配进程：有命中则就绪，零匹配则未就绪。
func probeName(_ context.Context, target string) ProbeResult {
	query, err := ParseNameTarget(target)
	if err != nil {
		return ProbeResult{OK: false, Message: "not found"}
	}
	n, enumErr := countMatchingProcesses(query)
	if enumErr != nil {
		return ProbeResult{
			OK:        false,
			Message:   "permission denied",
			PermError: true,
			Detail:    enumErr.Error(),
		}
	}
	if n > 0 {
		return ProbeResult{OK: true, Message: "alive", Detail: fmt.Sprintf("%d matching", n)}
	}
	return ProbeResult{OK: false, Message: "not found"}
}
