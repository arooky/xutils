package core

import (
	"net/url"
	"strings"
)

// serialize 重建 URL 字符串。normalize 为真时对副本套 §2.2.1，不改写原 *url.URL。
func serialize(u *url.URL, normalize bool) string {
	if u == nil {
		return ""
	}
	if !normalize {
		return u.String()
	}
	c := *u
	applyNormalize(&c)
	return c.String()
}

// applyNormalize 写死规则：scheme 小写；剥 http:80 与 https:443；不补空 path。
func applyNormalize(u *url.URL) {
	u.Scheme = strings.ToLower(u.Scheme)
	if !isDefaultPort(u.Scheme, u.Port()) {
		return
	}
	if u.Host == "" {
		return
	}
	// IPv6 字面量（含 zone）以 '[' 开头。从原 Host 去掉 ":port"，保留方括号。
	// 不用 Hostname()+ParseIP：zone 会使 ParseIP 失败，从而写成无方括号 host。
	if strings.HasPrefix(u.Host, "[") {
		if i := strings.LastIndex(u.Host, "]:"); i >= 0 {
			u.Host = u.Host[:i+1]
		}
		return
	}
	host := u.Hostname()
	if host == "" {
		return
	}
	u.Host = host
}

func isDefaultPort(scheme, port string) bool {
	switch scheme {
	case "http":
		return port == "80"
	case "https":
		return port == "443"
	default:
		return false
	}
}
