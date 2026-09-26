package core

import (
	"fmt"
	"net/url"
	"strings"
)

// Set 解析 URI 后设置/覆盖 query。同 key 后者覆盖；非法 URI 为 invalid_input。
func Set(raw string, pairTokens []string) Outcome {
	return SetWith(raw, pairTokens, false)
}

// SetWith 与 Set 相同，normalize 为真时对 href 套 §2.2.1。
func SetWith(raw string, pairTokens []string, normalize bool) Outcome {
	out := Outcome{Command: CommandSet}

	assignments, err := collapseAssignments(pairTokens)
	if err != nil {
		out.ExitCode = ExitUsage
		out.Err = err
		return out
	}

	u, input, perr := parseLiteral(raw)
	if perr != nil {
		out.ExitCode = ExitInvalidInput
		out.Err = perr
		return out
	}

	u.RawQuery = applyAssignments(u.RawQuery, assignments)

	out.ExitCode = ExitOK
	out.Set = &SetReport{
		Input:       input,
		Set:         assignments,
		Href:        serialize(u, normalize),
		HostUnicode: hostUnicode(u.Hostname()),
	}
	return out
}

// CollapseAssignments 按首次出现键序折叠 key=value（同 key 后者覆盖）。
// 非法 token（无 `=`、key 为空、空列表）返回 usage_error。纯函数，供 CLI 在读 stdin 前校验 `--set`。
func CollapseAssignments(tokens []string) ([]QueryPair, *Error) {
	return collapseAssignments(tokens)
}

func collapseAssignments(tokens []string) ([]QueryPair, *Error) {
	if len(tokens) == 0 {
		return nil, &Error{
			Code:    CodeUsageError,
			Message: "set 需要 <url> <key>=<value>...（例如：urlx set \"https://example.com/search?q=old\" \"q=xutils\"）",
		}
	}
	order := make([]string, 0, len(tokens))
	last := make(map[string]string, len(tokens))
	seen := make(map[string]bool, len(tokens))
	for _, tok := range tokens {
		key, value, ok := strings.Cut(tok, "=")
		if !ok {
			return nil, &Error{
				Code:    CodeUsageError,
				Message: fmt.Sprintf("%s: 需要 <key>=<value>", RedactPassword(tok)),
			}
		}
		if key == "" {
			return nil, &Error{
				Code:    CodeUsageError,
				Message: "set 的 key 不能为空",
			}
		}
		if !seen[key] {
			order = append(order, key)
			seen[key] = true
		}
		last[key] = value
	}
	out := make([]QueryPair, 0, len(order))
	for _, k := range order {
		out = append(out, QueryPair{Key: k, Value: last[k]})
	}
	return out, nil
}

// applyAssignments 覆盖 query：未改动段保留原文，只有被写的段用 PathEscape 重写。
func applyAssignments(rawQuery string, assignments []QueryPair) string {
	segs := splitQuerySegments(rawQuery)
	for _, a := range assignments {
		segs = overwriteSegment(segs, a)
	}
	return joinSegments(segs)
}

func overwriteSegment(segs []querySegment, a QueryPair) []querySegment {
	rewritten := querySegment{
		raw: escapeQueryPart(a.Key) + "=" + escapeQueryPart(a.Value),
		key: a.Key,
		val: a.Value,
	}
	found := false
	out := make([]querySegment, 0, len(segs)+1)
	for _, s := range segs {
		if s.key != a.Key {
			out = append(out, s)
			continue
		}
		if !found {
			out = append(out, rewritten)
			found = true
		}
	}
	if !found {
		out = append(out, rewritten)
	}
	return out
}

// escapeQueryPart 用 PathEscape 重写 query 分量：空格为 %20，+ 保持加号。
// PathEscape 留下的裸 & 会拆段，因此再写成 %26。不用 QueryEscape。
func escapeQueryPart(s string) string {
	escaped := url.PathEscape(s)
	if !strings.Contains(escaped, "&") {
		return escaped
	}
	var b strings.Builder
	b.Grow(len(escaped) + 2)
	for i := 0; i < len(escaped); i++ {
		if escaped[i] == '&' {
			b.WriteString("%26")
			continue
		}
		b.WriteByte(escaped[i])
	}
	return b.String()
}

func joinSegments(segs []querySegment) string {
	if len(segs) == 0 {
		return ""
	}
	parts := make([]string, len(segs))
	for i, s := range segs {
		parts[i] = s.raw
	}
	return strings.Join(parts, "&")
}
