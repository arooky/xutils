package core

import (
	"fmt"
	"strings"
	"time"
)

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

// ParseName 校验一次查找的主机名。trim 后非空、不含空白、不是带 scheme 的 URL。
func ParseName(raw string) (string, *Error) {
	name := strings.TrimSpace(raw)
	if name == "" {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: "主机名为空",
		}
	}
	if strings.ContainsAny(name, " \t\r\n") {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("主机名含空白：%s", raw),
		}
	}
	if strings.Contains(name, "://") {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("主机名不能是 URL：%s", name),
		}
	}
	return name, nil
}

// ParseTypes 解析 --type：仅 A / AAAA，逗号分隔、大小写不敏感、去重后稳定序 A 然后 AAAA。
func ParseTypes(raw string) ([]string, *Error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return nil, &Error{
			Code:    CodeInvalidInput,
			Message: "--type 不能为空",
		}
	}
	seenA, seenAAAA := false, false
	for _, part := range strings.Split(s, ",") {
		tok := strings.ToUpper(strings.TrimSpace(part))
		if tok == "" {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--type 非法：%s", raw),
			}
		}
		switch tok {
		case "A":
			seenA = true
		case "AAAA":
			seenAAAA = true
		default:
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--type 仅支持 A / AAAA，得到 %s", tok),
			}
		}
	}
	out := make([]string, 0, 2)
	if seenA {
		out = append(out, "A")
	}
	if seenAAAA {
		out = append(out, "AAAA")
	}
	return out, nil
}

// NetworkFor 把查询类型映射为 net.Resolver.LookupIP 的 network：ip / ip4 / ip6。
func NetworkFor(types []string) string {
	hasA, hasAAAA := false, false
	for _, t := range types {
		switch t {
		case "A":
			hasA = true
		case "AAAA":
			hasAAAA = true
		}
	}
	if hasA && hasAAAA {
		return "ip"
	}
	if hasA {
		return "ip4"
	}
	return "ip6"
}
