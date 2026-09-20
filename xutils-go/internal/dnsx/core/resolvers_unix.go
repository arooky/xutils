//go:build !windows

package core

import (
	"net"

	"github.com/miekg/dns"
)

// systemNameservers 读 /etc/resolv.conf。DNS 是 I/O；测试应注入 LookupSOAFunc。
func systemNameservers() []string {
	cfg, err := dns.ClientConfigFromFile("/etc/resolv.conf")
	if err != nil || cfg == nil {
		return nil
	}
	port := cfg.Port
	if port == "" {
		port = "53"
	}
	seen := map[string]struct{}{}
	var out []string
	for _, s := range cfg.Servers {
		if s == "" {
			continue
		}
		addr := net.JoinHostPort(s, port)
		if _, ok := seen[addr]; ok {
			continue
		}
		seen[addr] = struct{}{}
		out = append(out, addr)
	}
	return out
}
