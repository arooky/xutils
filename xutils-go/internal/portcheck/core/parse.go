package core

import (
	"fmt"
	"net"
	"strconv"
	"strings"
	"time"
)

// Target 是解析后的主机与端口。
type Target struct {
	Host string
	Port int
}

// Address 返回规范化 host:port（IPv6 带方括号）。
func (t Target) Address() string {
	return net.JoinHostPort(t.Host, strconv.Itoa(t.Port))
}

// ParseDuration 解析 Go duration。空串非法。负值与 0 由 CLI 判用法错误。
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

// ParseArgs 从位置参数解析目标：<host:port> 或 <host> <port>。
func ParseArgs(args []string) (Target, *Error) {
	switch len(args) {
	case 1:
		return ParseHostPort(args[0])
	case 2:
		return ParseHostAndPort(args[0], args[1])
	default:
		return Target{}, &Error{
			Code:    CodeUsageError,
			Message: "需要 <host:port> 或 <host> <port>",
		}
	}
}

// ParseHostPort 校验 host:port / [ipv6]:port，端口 1–65535。
func ParseHostPort(target string) (Target, *Error) {
	h, p, splitErr := net.SplitHostPort(target)
	if splitErr != nil {
		return Target{}, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("目标非法（需要 host:port 或 [ipv6]:port）：%s", target),
		}
	}
	return ParseHostAndPort(h, p)
}

// ParseHostAndPort 校验分开的主机与端口。
func ParseHostAndPort(host, portStr string) (Target, *Error) {
	host = strings.TrimSpace(host)
	if host == "" {
		return Target{}, &Error{
			Code:    CodeInvalidInput,
			Message: "主机为空",
		}
	}
	n, convErr := strconv.Atoi(strings.TrimSpace(portStr))
	if convErr != nil {
		return Target{}, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("端口非法：%s", portStr),
		}
	}
	if n < 1 || n > 65535 {
		return Target{}, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("端口越界：%d（允许 1-65535）", n),
		}
	}
	return Target{Host: host, Port: n}, nil
}
