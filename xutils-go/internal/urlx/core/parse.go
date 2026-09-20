package core

import (
	"fmt"
	"net"
	"net/url"
	"strings"
	"unicode"

	"golang.org/x/net/idna"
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
	if idnaErr := applyIDNA(u); idnaErr != nil {
		return nil, input, idnaErr
	}
	return u, input, nil
}

// applyIDNA 把非 ASCII 注册名写成 A-label。ASCII / punycode / IP 原样保留。纯函数，不查网。
func applyIDNA(u *url.URL) *Error {
	host := u.Hostname()
	if host == "" || net.ParseIP(host) != nil || isASCII(host) {
		return nil
	}
	ascii, err := idna.Lookup.ToASCII(host)
	if err != nil || ascii == "" {
		return &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 非法 IDNA 主机名", host),
		}
	}
	if port := u.Port(); port != "" {
		u.Host = ascii + ":" + port
	} else {
		u.Host = ascii
	}
	return nil
}

func isASCII(s string) bool {
	for i := 0; i < len(s); i++ {
		if s[i] > 127 {
			return false
		}
	}
	return true
}

// hostUnicode 按 §2.2.2 产出 ToUnicode 展示值。ASCII 非 A-label 等于 host；失败返回 nil（JSON null，不改退出码）。
func hostUnicode(host string) *string {
	if host == "" || net.ParseIP(host) != nil {
		s := host
		return &s
	}
	if !strings.Contains(strings.ToLower(host), "xn--") {
		s := host
		return &s
	}
	decoded, err := idna.Lookup.ToUnicode(host)
	if err != nil || decoded == "" {
		return nil
	}
	return &decoded
}

// Parse 把用户字面量拆成 ParseReport（不做 --normalize）。失败返回 invalid_input。
func Parse(raw string) Outcome {
	return ParseWith(raw, false)
}

// ParseWith 与 Parse 相同，normalize 为真时对 normalized 套 §2.2.1。
func ParseWith(raw string, normalize bool) Outcome {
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
			Input:       input,
			Scheme:      u.Scheme,
			User:        user,
			Password:    password,
			Host:        u.Hostname(),
			HostUnicode: hostUnicode(u.Hostname()),
			Port:        u.Port(),
			HostPort:    u.Host,
			Path:        u.Path,
			Opaque:      u.Opaque,
			RawQuery:    u.RawQuery,
			Query:       query,
			Fragment:    u.Fragment,
			Normalized:  serialize(u, normalize),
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
