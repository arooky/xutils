package core

import (
	"fmt"
	"net"
	"net/url"
	"strconv"
	"strings"
	"time"
)

// ParseKind 解析位置参数 kind（大小写不敏感）。非法时 ok=false。
func ParseKind(s string) (Kind, bool) {
	switch Kind(strings.ToLower(strings.TrimSpace(s))) {
	case KindFile, KindTCP, KindHTTP, KindPid:
		return Kind(strings.ToLower(strings.TrimSpace(s))), true
	default:
		return "", false
	}
}

// ParseDuration 解析 Go duration。空串非法。
func ParseDuration(name, s string) (time.Duration, *Error) {
	if strings.TrimSpace(s) == "" {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 非法 duration：%s", name, s),
		}
	}
	d, err := time.ParseDuration(s)
	if err != nil {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 非法 duration：%s", name, s),
		}
	}
	return d, nil
}

// ParseStatusList 解析 --expect-status 逗号分隔整数。空串表示默认 2xx（返回 nil）。
func ParseStatusList(s string) ([]int, *Error) {
	s = strings.TrimSpace(s)
	if s == "" {
		return nil, nil
	}
	parts := strings.Split(s, ",")
	out := make([]int, 0, len(parts))
	for _, p := range parts {
		p = strings.TrimSpace(p)
		if p == "" {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: "--expect-status 格式非法：空段",
			}
		}
		n, err := strconv.Atoi(p)
		if err != nil {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--expect-status 非整数：%s", p),
			}
		}
		if n < 0 || n > 999 {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--expect-status 状态码越界：%d", n),
			}
		}
		out = append(out, n)
	}
	return out, nil
}

// ParseTCPTarget 校验 host:port / [ipv6]:port，端口 1–65535。
func ParseTCPTarget(target string) (host string, port int, err *Error) {
	h, p, splitErr := net.SplitHostPort(target)
	if splitErr != nil {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("tcp 目标非法（需要 host:port 或 [ipv6]:port）：%s", target),
		}
	}
	if strings.TrimSpace(h) == "" {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("tcp 主机为空：%s", target),
		}
	}
	n, convErr := strconv.Atoi(p)
	if convErr != nil {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("tcp 端口非法：%s", p),
		}
	}
	if n < 1 || n > 65535 {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("tcp 端口越界：%d（允许 1-65535）", n),
		}
	}
	return h, n, nil
}

// ParseHTTPTarget 要求 http:// 或 https://。
func ParseHTTPTarget(target string) (*url.URL, *Error) {
	u, err := url.Parse(target)
	if err != nil || u.Scheme == "" || u.Host == "" {
		return nil, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("http 目标必须是带 scheme 的 URL（http:// 或 https://）：%s", target),
		}
	}
	scheme := strings.ToLower(u.Scheme)
	if scheme != "http" && scheme != "https" {
		return nil, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("http 目标 scheme 必须是 http 或 https：%s", u.Scheme),
		}
	}
	return u, nil
}

// ParsePID 解析 pid 目标：无符号正十进制整数，范围 1–4294967295。
func ParsePID(target string) (int, *Error) {
	s := strings.TrimSpace(target)
	invalid := func() (int, *Error) {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("pid 目标必须是 1–4294967295 的正十进制整数：%s", target),
		}
	}
	if s == "" || strings.HasPrefix(s, "+") || strings.HasPrefix(s, "-") {
		return invalid()
	}
	n, err := strconv.ParseUint(s, 10, 32)
	if err != nil || n < 1 {
		return invalid()
	}
	return int(n), nil
}
