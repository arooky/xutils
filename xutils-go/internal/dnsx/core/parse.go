package core

import (
	"fmt"
	"net"
	"strconv"
	"strings"
	"time"
	"unicode"

	"github.com/miekg/dns"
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

// ParseName 校验一次查找的主机名。
// 首尾空白与内部空白用同一套 Unicode 空白（unicode.IsSpace，与 strings.TrimSpace 一致），
// 含 VT、FF、NBSP。不做大小写折叠、尾点剥离或 IDNA。
func ParseName(raw string) (string, *Error) {
	name := strings.TrimSpace(raw)
	if name == "" {
		return "", &Error{
			Code:    CodeInvalidInput,
			Message: "主机名为空",
		}
	}
	if strings.ContainsFunc(name, unicode.IsSpace) {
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

func invalidServer(msg string) *Error {
	return &Error{Code: CodeInvalidInput, Message: msg}
}

// ParseServer 规范化 --server 为 host:port（缺省端口 53）。空串表示调用方未指定。
func ParseServer(raw string) (string, *Error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return "", invalidServer("--server 不能为空")
	}
	if strings.ContainsAny(s, " \t\r\n") {
		return "", invalidServer(fmt.Sprintf("--server 含空白：%s", raw))
	}
	if strings.Contains(s, "://") {
		return "", invalidServer(fmt.Sprintf("--server 不能是 URL：%s", s))
	}
	if strings.ContainsAny(s, `/`) {
		return "", invalidServer(fmt.Sprintf("--server 不能含路径：%s", s))
	}

	host, port, err := splitServer(s)
	if err != nil {
		return "", invalidServer(err.Error())
	}
	if host == "" {
		return "", invalidServer(fmt.Sprintf("--server 主机为空：%s", s))
	}
	if port == "" {
		port = "53"
	}
	n, convErr := strconv.Atoi(port)
	if convErr != nil || n < 1 || n > 65535 {
		return "", invalidServer(fmt.Sprintf("--server 端口非法：%s", s))
	}
	return net.JoinHostPort(host, strconv.Itoa(n)), nil
}

func splitServer(s string) (host, port string, err error) {
	if ip := net.ParseIP(s); ip != nil {
		return ip.String(), "", nil
	}
	if strings.HasPrefix(s, "[") {
		if strings.HasSuffix(s, "]") && !strings.Contains(s, "]:") {
			inner := s[1 : len(s)-1]
			if net.ParseIP(inner) == nil {
				return "", "", fmt.Errorf("--server 非法 IPv6：%s", s)
			}
			return inner, "", nil
		}
		h, p, e := net.SplitHostPort(s)
		if e != nil {
			return "", "", fmt.Errorf("--server 非法：%s", s)
		}
		return h, p, nil
	}
	switch strings.Count(s, ":") {
	case 0:
		return s, "", nil
	case 1:
		h, p, e := net.SplitHostPort(s)
		if e != nil {
			return "", "", fmt.Errorf("--server 非法：%s", s)
		}
		return h, p, nil
	default:
		return "", "", fmt.Errorf("--server 非法：%s（IPv6 请用 [::1] 或 [::1]:port）", s)
	}
}

// ParseTypes 解析 --type：A / AAAA（可组合）或单独的 MX / TXT / NS / CNAME / PTR / SOA。
// 逗号分隔、大小写不敏感、去重后稳定序 A、AAAA、MX、TXT、NS、CNAME、PTR、SOA。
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
		case "A", "AAAA", "MX", "TXT", "NS", "CNAME", "PTR", "SOA":
			seen[tok] = true
		default:
			return nil, &Error{
				Code:    CodeInvalidInput,
				Message: fmt.Sprintf("--type 仅支持 A / AAAA / MX / TXT / NS / CNAME / PTR / SOA，得到 %s", tok),
			}
		}
	}
	if err := validateTypeCombo(seen); err != nil {
		return nil, err
	}
	out := make([]string, 0, 2)
	for _, t := range []string{"A", "AAAA", "MX", "TXT", "NS", "CNAME", "PTR", "SOA"} {
		if seen[t] {
			out = append(out, t)
		}
	}
	return out, nil
}

func validateTypeCombo(seen map[string]bool) *Error {
	ip := seen["A"] || seen["AAAA"]
	other := 0
	for _, t := range []string{"MX", "TXT", "NS", "CNAME", "PTR", "SOA"} {
		if seen[t] {
			other++
		}
	}
	if ip && other > 0 {
		return &Error{
			Code:    CodeInvalidInput,
			Message: "--type 不能把 A/AAAA 与 MX/TXT/NS/CNAME/PTR/SOA 组合",
		}
	}
	if other > 1 {
		return &Error{
			Code:    CodeInvalidInput,
			Message: "--type MX / TXT / NS / CNAME / PTR / SOA 每次只能选一种",
		}
	}
	return nil
}

// PtrQueryName 把 IP 字面量写成 in-addr.arpa / ip6.arpa；已是 arpa 或其它名字则原样返回。
func PtrQueryName(name string) string {
	s := strings.TrimSpace(name)
	if ip := net.ParseIP(s); ip != nil {
		arpa, err := dns.ReverseAddr(ip.String())
		if err == nil {
			return arpa
		}
	}
	return s
}

// PtrLookupAddr 把 PTR 查询名还原为 LookupAddr 可用的 IP 字面量；无法还原则返回原名。
func PtrLookupAddr(name string) string {
	s := strings.TrimSpace(name)
	if ip := net.ParseIP(s); ip != nil {
		return ip.String()
	}
	if ip := ArpaToIP(s); ip != nil {
		return ip.String()
	}
	return s
}

// ArpaToIP 把 *.in-addr.arpa / *.ip6.arpa 还原为 IP；无法识别则返回 nil。
func ArpaToIP(name string) net.IP {
	n := strings.ToLower(strings.TrimSpace(name))
	n = strings.TrimSuffix(n, ".")
	if strings.HasSuffix(n, ".in-addr.arpa") {
		labels := strings.TrimSuffix(n, ".in-addr.arpa")
		parts := strings.Split(labels, ".")
		if len(parts) != 4 {
			return nil
		}
		ip := net.ParseIP(parts[3] + "." + parts[2] + "." + parts[1] + "." + parts[0])
		if ip == nil {
			return nil
		}
		return ip.To4()
	}
	if strings.HasSuffix(n, ".ip6.arpa") {
		labels := strings.TrimSuffix(n, ".ip6.arpa")
		parts := strings.Split(labels, ".")
		if len(parts) != 32 {
			return nil
		}
		var b [16]byte
		for i := 0; i < 32; i += 2 {
			if len(parts[i]) != 1 || len(parts[i+1]) != 1 {
				return nil
			}
			lo, err1 := strconv.ParseUint(parts[i], 16, 4)
			hi, err2 := strconv.ParseUint(parts[i+1], 16, 4)
			if err1 != nil || err2 != nil {
				return nil
			}
			b[15-i/2] = byte(hi)<<4 | byte(lo)
		}
		return net.IP(b[:])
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

// ParseRepeat 解析 --repeat：必须是整数且 ≥ 2。空串非法（调用方仅在 flag 出现后调用）。
func ParseRepeat(raw string) (int, *Error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: "--repeat 不能为空",
		}
	}
	n, err := strconv.Atoi(s)
	if err != nil {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("--repeat 必须是整数且 ≥ 2，得到 %s", raw),
		}
	}
	if n < 2 {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("--repeat 必须 ≥ 2，得到 %d", n),
		}
	}
	return n, nil
}

// ParseJobs 解析 --jobs：十进制整数且在 1–64。空串非法（调用方仅在 flag 出现后调用）。
func ParseJobs(raw string) (int, *Error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: "--jobs 不能为空",
		}
	}
	n, err := strconv.Atoi(s)
	if err != nil || n < 1 || n > 64 {
		return 0, &Error{
			Code:    CodeInvalidInput,
			Message: fmt.Sprintf("--jobs 必须是 1–64 的整数，得到 %s", raw),
		}
	}
	return n, nil
}

// LookupKind 是 -v 查找摘要里的查询族：ip / ip4 / ip6 / mx / txt / ns / cname / ptr / soa。
func LookupKind(types []string) string {
	if len(types) == 1 {
		switch types[0] {
		case "MX":
			return "mx"
		case "TXT":
			return "txt"
		case "NS":
			return "ns"
		case "CNAME":
			return "cname"
		case "PTR":
			return "ptr"
		case "SOA":
			return "soa"
		}
	}
	return NetworkFor(types)
}
