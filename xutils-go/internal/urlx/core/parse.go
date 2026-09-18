package core

import (
	"fmt"
	"net/url"
	"strings"
	"unicode"
)

// parseLiteral 按 §2.2 词法规则解析一条 URI。失败时 input 仍是 trim 后的原文（空串除外）。
func parseLiteral(raw string) (u *url.URL, input string, err *Error) {
	input = strings.TrimSpace(raw)
	if input == "" {
		return nil, "", &Error{Code: CodeInvalidInput, Message: "URL/URI 为空"}
	}
	if strings.ContainsFunc(input, unicode.IsSpace) {
		return nil, input, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 含未编码空白，无法解析为 URL/URI", input),
		}
	}
	u, perr := url.Parse(input)
	if perr != nil {
		return nil, input, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 无法解析为 URL/URI", input),
		}
	}
	return u, input, nil
}

// Parse 把用户字面量拆成 ParseReport。失败返回 invalid_input。
func Parse(raw string) Outcome {
	u, input, perr := parseLiteral(raw)
	if perr != nil {
		return Outcome{
			Command:  CommandName,
			ExitCode: ExitInvalidInput,
			Err:      perr,
		}
	}

	user := ""
	password := ""
	if u.User != nil {
		user = u.User.Username()
		if p, ok := u.User.Password(); ok {
			password = p
		}
	}

	query := splitQuery(u.RawQuery)
	if query == nil {
		query = []QueryPair{}
	}

	return Outcome{
		Command:  CommandName,
		ExitCode: ExitOK,
		Report: &ParseReport{
			Input:      input,
			Scheme:     u.Scheme,
			User:       user,
			Password:   password,
			Host:       u.Hostname(),
			Port:       u.Port(),
			HostPort:   u.Host,
			Path:       u.Path,
			Opaque:     u.Opaque,
			RawQuery:   u.RawQuery,
			Query:      query,
			Fragment:   u.Fragment,
			Normalized: u.String(),
		},
	}
}

// splitQuery 按 & 保序拆 query；不用 url.ParseQuery / QueryUnescape（避免丢顺序、+ 当空格）。
func splitQuery(raw string) []QueryPair {
	if raw == "" {
		return []QueryPair{}
	}
	parts := strings.Split(raw, "&")
	out := make([]QueryPair, 0, len(parts))
	for _, p := range parts {
		if p == "" {
			continue
		}
		key, value, found := strings.Cut(p, "=")
		if !found {
			value = ""
		}
		out = append(out, QueryPair{
			Key:   unescapeComponent(key),
			Value: unescapeComponent(value),
		})
	}
	return out
}

func unescapeComponent(s string) string {
	// PathUnescape 只做百分号解码，不把 + 当空格（设计文档 §2.2）。
	decoded, err := url.PathUnescape(s)
	if err != nil {
		return s
	}
	return decoded
}
