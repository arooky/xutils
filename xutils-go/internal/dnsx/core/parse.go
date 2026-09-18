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

// ParseTypes 解析 --type：A / AAAA（可组合）或单独的 MX / TXT / NS。
// 逗号分隔、大小写不敏感、去重后稳定序 A、AAAA、MX、TXT、NS。
func ParseTypes(raw string) ([]string, *Error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return nil, &Error{
			Code:    CodeInvalidInput,
			Message: "--type 不能为空",
		}
	}
	seen := map[string]bool{}
	for _, part := range strings.Split(s, ",") {
		tok := strings.ToUpper(strings.TrimSpace(part))
		if tok == "" {
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--type 非法：%s", raw),
			}
		}
		switch tok {
		case "A", "AAAA", "MX", "TXT", "NS":
			seen[tok] = true
		default:
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--type 仅支持 A / AAAA / MX / TXT / NS，得到 %s", tok),
			}
		}
	}
	if err := validateTypeCombo(seen); err != nil {
		return nil, err
	}
	out := make([]string, 0, 2)
	for _, t := range []string{"A", "AAAA", "MX", "TXT", "NS"} {
		if seen[t] {
			out = append(out, t)
		}
	}
	return out, nil
}

func validateTypeCombo(seen map[string]bool) *Error {
	ip := seen["A"] || seen["AAAA"]
	other := 0
	for _, t := range []string{"MX", "TXT", "NS"} {
		if seen[t] {
			other++
		}
	}
	if ip && other > 0 {
		return &Error{
			Code:    CodeInvalidInput,
			Message: "--type 不能把 A/AAAA 与 MX/TXT/NS 组合",
		}
	}
	if other > 1 {
		return &Error{
			Code:    CodeInvalidInput,
			Message: "--type MX / TXT / NS 每次只能选一种",
		}
	}
	return nil
}

// NetworkFor 把 A/AAAA 查询类型映射为 net.Resolver.LookupIP 的 network：ip / ip4 / ip6。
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

// LookupKind 是 -v 查找摘要里的查询族：ip / ip4 / ip6 / mx / txt / ns。
func LookupKind(types []string) string {
	if len(types) == 1 {
		switch types[0] {
		case "MX":
			return "mx"
		case "TXT":
			return "txt"
		case "NS":
			return "ns"
		}
	}
	return NetworkFor(types)
}
