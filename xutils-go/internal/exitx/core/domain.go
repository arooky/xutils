package core

import (
	"fmt"
	"strings"
)

// KnownDomains 是 --domain 合法取值（设计文档 §2.1.1）。稳定序与查表一致。
var KnownDomains = []string{DomainPOSIX, DomainWin32, DomainNTStatus, DomainErrno}

func isKnownDomain(tok string) bool {
	for _, d := range KnownDomains {
		if tok == d {
			return true
		}
	}
	return false
}

// ParseDomainTokens 解析 --domain 原始值：可重复、去重、不拆逗号。
// raw 为 nil 或长度为 0 → 返回 nil（表示不过滤，列出全部命中）。
// 未知 token / 空白 token → invalid_input（退出码 3）。
func ParseDomainTokens(raw []string) ([]string, *Error) {
	if len(raw) == 0 {
		return nil, nil
	}
	seen := make(map[string]bool, len(KnownDomains))
	out := make([]string, 0, len(raw))
	for _, item := range raw {
		tok := strings.TrimSpace(item)
		if tok == "" {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: "--domain 不能为空（允许 posix、win32、ntstatus、errno）",
			}
		}
		if !isKnownDomain(tok) {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("未知 domain：%s（允许 posix、win32、ntstatus、errno）", tok),
			}
		}
		if seen[tok] {
			continue
		}
		seen[tok] = true
		out = append(out, tok)
	}
	return out, nil
}

func filterMatches(matches []Match, allow []string) []Match {
	if len(allow) == 0 {
		if matches == nil {
			return []Match{}
		}
		return matches
	}
	set := make(map[string]bool, len(allow))
	for _, d := range allow {
		set[d] = true
	}
	out := make([]Match, 0, len(matches))
	for _, m := range matches {
		if set[m.Domain] {
			out = append(out, m)
		}
	}
	return out
}
