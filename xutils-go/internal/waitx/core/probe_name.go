package core

import (
	"context"
	"errors"
	"fmt"
)

var errPartialNameRead = errors.New("process table incomplete")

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

// probeName 存在一个命中即可证明正在运行。只有完整的零命中才能证明反向条件。
func probeName(_ context.Context, target string) ProbeResult {
	query, err := ParseNameTarget(target)
	if err != nil {
		return ProbeResult{Message: "invalid name", incomplete: true}
	}
	return nameResult(countMatchingProcesses(query))
}

func nameResult(n int, enumErr error) ProbeResult {
	if n > 0 {
		detail := fmt.Sprintf("%d matching", n)
		if enumErr != nil {
			detail = "at least " + detail
		}
		return ProbeResult{OK: true, Message: "alive", Detail: detail}
	}
	if errors.Is(enumErr, errPartialNameRead) {
		return ProbeResult{Message: errPartialNameRead.Error(), Detail: enumErr.Error(), incomplete: true}
	}
	if enumErr != nil {
		return ProbeResult{
			OK:        false,
			Message:   "permission denied",
			PermError: true,
			Detail:    enumErr.Error(),
		}
	}
	return ProbeResult{OK: false, Message: "not found"}
}
