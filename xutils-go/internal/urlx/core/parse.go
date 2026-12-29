package core

import (
	"fmt"
	"net/netip"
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
			Message: fmt.Sprintf("%s: 含未编码空白，无法解析为 URL/URI", RedactPassword(input)),
		}
	}
	u, perr := url.Parse(input)
	if perr != nil {
		return nil, input, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 无法解析为 URL/URI", RedactPassword(input)),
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
	if host == "" || isIPAddress(host) || isASCII(host) {
		return nil
	}
	ascii, err := idna.Lookup.ToASCII(host)
	if err != nil || ascii == "" {
		return &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s: 非法 IDNA 主机名", host),
		}
	}
	// 只替换注册名，保留 Host 的原后缀；Port() 无法区分无端口与显式空端口。
	u.Host = ascii + strings.TrimPrefix(u.Host, host)
	return nil
}

// isIPAddress 使用标准库识别 IP（含 IPv6 zone）；zone 不是 IDNA 注册名。
func isIPAddress(host string) bool {
	_, err := netip.ParseAddr(host)
	return err == nil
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
	if host == "" || isIPAddress(host) {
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
	normalized := serialize(u, normalize)
	var quietURL string
	if u.User != nil {
		user = u.User.Username()
		if p, ok := u.User.Password(); ok && p != "" {
			quietURL = normalized
			password = "***"
			input = maskParsedURL(input)
			normalized = maskParsedURL(normalized)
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
			Normalized:  normalized,
			quietURL:    quietURL,
		},
	}
}

// 已解析的 userinfo 只在首个 authority 内。保持查询、路径和百分号编码的原始拼写。
func maskParsedURL(s string) string {
	before, rest, found := strings.Cut(s, "//")
	if !found {
		return "***"
	}
	end := strings.IndexAny(rest, "/?#")
	if end < 0 {
		end = len(rest)
	}
	return before + "//" + redactAuthority(rest[:end]) + rest[end:]
}

// querySegment 是 query 的一段原文及其解码后的 key/value。set 未改动段必须留 raw。
type querySegment struct {
	raw string
	key string
	val string
}

// splitQuerySegments 按 & 保序拆 query，丢弃空段。不用 url.ParseQuery（避免丢顺序、+ 当空格）。
func splitQuerySegments(raw string) []querySegment {
	if raw == "" {
		return nil
	}
	parts := strings.Split(raw, "&")
	out := make([]querySegment, 0, len(parts))
	for _, p := range parts {
		if p == "" {
			continue
		}
		key, value, found := strings.Cut(p, "=")
		if !found {
			value = ""
		}
		out = append(out, querySegment{
			raw: p,
			key: unescapeComponent(key),
			val: unescapeComponent(value),
		})
	}
	return out
}

// splitQuery 按 & 保序拆 query；不用 url.ParseQuery / QueryUnescape（避免丢顺序、+ 当空格）。
func splitQuery(raw string) []QueryPair {
	segs := splitQuerySegments(raw)
	out := make([]QueryPair, 0, len(segs))
	for _, s := range segs {
		out = append(out, QueryPair{Key: s.key, Value: s.val})
	}
	return out
}

// RedactPassword 遮蔽诊断文本里 userinfo 的非空密码。成功分解的 URL 另按其 authority 处理。
//
// authority 从方案的 :// 或协议相对 // 起算，不把查询串里更晚的 :// 当成起点。
// 空白不断开 userinfo：畸形的 "user:secret value@host" 仍遮蔽密码。
// 同一段诊断里更晚的 URL 是下一段 authority，不并进没有路径的前一个 URL。
func RedactPassword(raw string) string {
	if raw == "" {
		return ""
	}
	var b strings.Builder
	b.Grow(len(raw))
	i := 0
	for i < len(raw) {
		content, ok := findAuthorityContent(raw, i)
		if !ok {
			b.WriteString(raw[i:])
			break
		}
		if content < i {
			b.WriteString(raw[i:])
			break
		}
		b.WriteString(raw[i:content])
		end := authorityEnd(raw, content)
		if end < content {
			end = content
		}
		b.WriteString(redactAuthority(raw[content:end]))
		if end <= i {
			if i >= len(raw) {
				break
			}
			b.WriteByte(raw[i])
			i++
			continue
		}
		i = end
	}
	return b.String()
}

// findAuthorityContent 返回从 from 起最早一处 authority 正文的下标（:// 或 // 之后）。
func findAuthorityContent(s string, from int) (int, bool) {
	if from < 0 || from > len(s) {
		return 0, false
	}
	best := -1
	if i := strings.Index(s[from:], "://"); i >= 0 {
		colon := from + i
		if schemeImmediatelyBefore(s, colon) {
			best = colon + len("://")
		}
	}
	search := from
	for search < len(s) {
		j := strings.Index(s[search:], "//")
		if j < 0 {
			break
		}
		abs := search + j
		if abs > 0 && s[abs-1] == ':' && schemeImmediatelyBefore(s, abs-1) {
			search = abs + len("//")
			continue
		}
		content := abs + len("//")
		if best < 0 || content < best {
			best = content
		}
		break
	}
	if best < 0 || best > len(s) {
		return 0, false
	}
	return best, true
}

func schemeImmediatelyBefore(s string, colon int) bool {
	if colon <= 0 || colon > len(s) {
		return false
	}
	i := colon - 1
	if i < 0 || !isSchemeByte(s[i]) {
		return false
	}
	for i >= 0 && isSchemeByte(s[i]) {
		i--
	}
	first := i + 1
	return first < colon && isAlpha(s[first])
}

func isSchemeByte(c byte) bool {
	return isAlpha(c) || (c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.'
}

func isAlpha(c byte) bool {
	return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
}

// authorityEnd 停在路径、查询或片段，也停在 content 之后才开始的下一个 URL。
// 不停在空白，以便畸形 userinfo 仍能看到 @。
// 下一个 scheme:// 或 // 的斜杠不算当前路径，否则无尾斜杠的前一个 URL 会吞掉后一个方案名。
func authorityEnd(s string, content int) int {
	if content < 0 || content > len(s) {
		return len(s)
	}
	for i := content; i < len(s); i++ {
		switch s[i] {
		case '?', '#':
			return i
		case '/':
			if start, ok := introducerStart(s, i, content); ok {
				return start
			}
			return i
		}
	}
	return len(s)
}

// introducerStart 在 slash 属于更晚一个 URL 的 "//" 时，返回该 URL 的起点。
func introducerStart(s string, slash, content int) (int, bool) {
	if slash < 0 || slash+1 >= len(s) || s[slash] != '/' || s[slash+1] != '/' {
		return 0, false
	}
	start := slash
	if slash > 0 && s[slash-1] == ':' && schemeImmediatelyBefore(s, slash-1) {
		start = schemeStart(s, slash-1)
	}
	if start <= content {
		return 0, false
	}
	return start, true
}

func schemeStart(s string, colon int) int {
	i := colon - 1
	for i >= 0 && isSchemeByte(s[i]) {
		i--
	}
	return i + 1
}

func redactAuthority(authority string) string {
	at := strings.LastIndex(authority, "@")
	if at <= 0 {
		return authority
	}
	userinfo := authority[:at]
	colon := strings.IndexByte(userinfo, ':')
	if colon < 0 || colon == len(userinfo)-1 {
		return authority
	}
	return userinfo[:colon+1] + "***" + authority[at:]
}

func unescapeComponent(s string) string {
	// PathUnescape 只做百分号解码，不把 + 当空格（设计文档 §2.2）。
	decoded, err := url.PathUnescape(s)
	if err != nil {
		return s
	}
	return decoded
}
