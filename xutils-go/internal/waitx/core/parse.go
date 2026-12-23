package core

import (
	"fmt"
	"net"
	"net/http"
	"net/url"
	"runtime"
	"strconv"
	"strings"
	"time"
)

// ParseKind 解析位置参数 kind（大小写不敏感）。非法时 ok=false。
func ParseKind(s string) (Kind, bool) {
	switch Kind(strings.ToLower(strings.TrimSpace(s))) {
	case KindFile, KindTCP, KindHTTP, KindPid, KindUnix, KindName, KindUDP:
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
	return parseHostPort("tcp", target)
}

// ParseUDPTarget 解析 udp 目标：单参数 host:port / [ipv6]:port，或双参数 host port。
// 单参数回显用户原文；双参数规范化为 JoinHostPort（IPv6 带方括号）。
func ParseUDPTarget(parts []string) (string, *Error) {
	switch len(parts) {
	case 1:
		if _, _, err := parseHostPort("udp", parts[0]); err != nil {
			return "", err
		}
		return parts[0], nil
	case 2:
		h, p, err := parseHostAndPort("udp", parts[0], parts[1], parts[0])
		if err != nil {
			return "", err
		}
		return net.JoinHostPort(h, strconv.Itoa(p)), nil
	default:
		return "", &Error{
			Code:    CodeUsageError,
			Message: "udp 需要 <host:port> 或 <host> <port>",
		}
	}
}

func parseHostPort(kind, target string) (host string, port int, err *Error) {
	h, p, splitErr := net.SplitHostPort(target)
	if splitErr != nil {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 目标非法（需要 host:port 或 [ipv6]:port）：%s", kind, target),
		}
	}
	return parseHostAndPort(kind, h, p, target)
}

func parseHostAndPort(kind, host, portStr, emptyHostHint string) (string, int, *Error) {
	host = strings.TrimSpace(host)
	if host == "" {
		hint := emptyHostHint
		if hint == "" {
			hint = host
		}
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 主机为空：%s", kind, hint),
		}
	}
	n, convErr := strconv.Atoi(strings.TrimSpace(portStr))
	if convErr != nil {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 端口非法：%s", kind, portStr),
		}
	}
	if n < 1 || n > 65535 {
		return "", 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("%s 端口越界：%d（允许 1-65535）", kind, n),
		}
	}
	return host, n, nil
}

// ParseHTTPTarget 要求 http:// 或 https://。
func ParseHTTPTarget(target string) (*url.URL, *Error) {
	u, err := url.Parse(target)
	if err != nil || u.Scheme == "" || u.Host == "" {
		return nil, &Error{
			Code:    CodeInvalidInput,
			Message: "HTTP目标须为完整的http://或https://地址；请检查主机、端口和转义字符",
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

// ParseHTTPMethod 解析显式 --method。仅允许 GET/HEAD（大小写不敏感）。空串与未知值均为用法错误。
func ParseHTTPMethod(s string) (string, *Error) {
	m := strings.ToUpper(strings.TrimSpace(s))
	switch m {
	case http.MethodGet, http.MethodHead:
		return m, nil
	default:
		got := s
		if strings.TrimSpace(s) == "" {
			got = "（空）"
		}
		return "", &Error{
			Code:    CodeUsageError,
			Message: fmt.Sprintf("--method 仅允许 GET 或 HEAD，得到 %s", got),
		}
	}
}

// ParseHTTPHeader 解析单条 --header <Name>:<Value>。以第一个冒号分割；名称与值 trim。
func ParseHTTPHeader(s string) (name, value string, err *Error) {
	i := strings.IndexByte(s, ':')
	if i < 0 {
		return "", "", &Error{
			Code:    CodeInvalidInput,
			Message: "--header 须写成 Name:Value，例如 X-Trace:1（不回显请求头值）",
		}
	}
	name = strings.TrimSpace(s[:i])
	value = strings.TrimSpace(s[i+1:])
	if name == "" {
		return "", "", &Error{
			Code:    CodeInvalidInput,
			Message: "--header 名称不能为空",
		}
	}
	return name, value, nil
}

// ParseHTTPUser 解析 --user <name:password>。以第一个冒号分割；用户名 trim。
// 缺冒号或 trim 后用户名为空 → invalid_input。空密码合法。
func ParseHTTPUser(s string) (user, pass string, err *Error) {
	i := strings.IndexByte(s, ':')
	if i < 0 {
		return "", "", &Error{
			Code:    CodeInvalidInput,
			Message: "--user 格式须为 name:password",
		}
	}
	user = strings.TrimSpace(s[:i])
	pass = s[i+1:]
	if user == "" {
		return "", "", &Error{
			Code:    CodeInvalidInput,
			Message: "--user 用户名不能为空",
		}
	}
	return user, pass, nil
}

// ParseUnixTarget 校验 unix 路径：trim 后非空。返回 trim 后的路径供探测使用。
func ParseUnixTarget(target string) (string, *Error) {
	s := strings.TrimSpace(target)
	if s == "" {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("unix 路径不能为空：%q", target),
		}
	}
	return s, nil
}

// ParseNameTarget 拒绝纯空白，Linux 的 comm 本身可以包含首尾空白。
func ParseNameTarget(target string) (string, *Error) {
	s := strings.TrimSpace(target)
	if s == "" {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("name 进程名不能为空：%q", target),
		}
	}
	if runtime.GOOS == "linux" {
		return target, nil
	}
	return s, nil
}
