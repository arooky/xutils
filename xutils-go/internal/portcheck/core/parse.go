package core

import (
	"fmt"
	"net"
	"net/netip"
	"strconv"
	"strings"
	"time"
	"unicode"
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
	target = strings.TrimSpace(target)
	h, p, splitErr := net.SplitHostPort(target)
	// SplitHostPort 只负责分隔，方括号在此语法中专用于 IPv6。
	if splitErr != nil || (strings.HasPrefix(target, "[") && !strings.Contains(h, ":")) || strings.IndexFunc(target, unicode.IsSpace) >= 0 {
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
	if !validHost(host) {
		return Target{}, &Error{Code: CodeInvalidInput, Message: fmt.Sprintf("主机非法（需要主机名、IPv4 或 IPv6）：%s", host)}
	}
	portStr = strings.TrimSpace(portStr)
	n, convErr := strconv.Atoi(portStr)
	if convErr != nil || strings.HasPrefix(portStr, "+") || strings.HasPrefix(portStr, "-") {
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

// validHost 在拨号前拒绝协议、路径、通配、畸形地址和空标签。
// 具体名称是否存在、接口名是否可用仍交给系统判断。
func validHost(host string) bool {
	if strings.Contains(host, ":") {
		ip, err := netip.ParseAddr(host)
		if err != nil || !ip.Is6() {
			return false
		}
		// netip 接受任意非空 zone，包括多余的分隔符。
		zone := ip.Zone()
		return !strings.ContainsAny(zone, "%:/\\[]*?#") && strings.IndexFunc(zone, func(r rune) bool {
			return unicode.IsSpace(r) || unicode.IsControl(r) || r == '\uFEFF' || r == '\uFFFD'
		}) < 0
	}
	// 全数字的点分串按 IPv4 解析，避免畸形 IPv4 落到名称解析。
	if strings.Contains(host, ".") && strings.Trim(host, "0123456789.") == "" {
		ip, err := netip.ParseAddr(host)
		return err == nil && ip.Is4()
	}
	// 允许带根点的全名、局域网名称和 Unicode 名称。长度限制由解析器处理。
	for label := range strings.SplitSeq(strings.TrimSuffix(host, "."), ".") {
		if label == "" || label[0] == '-' || label[len(label)-1] == '-' {
			return false
		}
		for _, r := range label {
			if r != '-' && r != '_' && !unicode.IsLetter(r) && !unicode.IsDigit(r) && !unicode.IsMark(r) {
				return false
			}
		}
	}
	return true
}
