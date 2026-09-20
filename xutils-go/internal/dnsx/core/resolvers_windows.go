//go:build windows

package core

import (
	"net"
	"unsafe"

	"golang.org/x/sys/windows"
)

// systemNameservers 从适配器 DNS 列表取 nameserver。DNS 是 I/O；测试应注入 LookupSOAFunc。
func systemNameservers() []string {
	var size uint32 = 15000
	var buf []byte
	for {
		buf = make([]byte, size)
		err := windows.GetAdaptersAddresses(windows.AF_UNSPEC, windows.GAA_FLAG_INCLUDE_PREFIX, 0, (*windows.IpAdapterAddresses)(unsafe.Pointer(&buf[0])), &size)
		if err == nil {
			break
		}
		if err != windows.ERROR_BUFFER_OVERFLOW {
			return nil
		}
		if size <= uint32(len(buf)) {
			return nil
		}
	}
	if size == 0 {
		return nil
	}
	seen := map[string]struct{}{}
	var out []string
	for aa := (*windows.IpAdapterAddresses)(unsafe.Pointer(&buf[0])); aa != nil; aa = aa.Next {
		for dns := aa.FirstDnsServerAddress; dns != nil; dns = dns.Next {
			ip := dns.Address.IP()
			if ip == nil || ip.IsUnspecified() || ip.IsMulticast() {
				continue
			}
			if ip.To4() == nil && len(ip) >= net.IPv6len && ip[0] == 0xfe && ip[1] == 0xc0 {
				continue
			}
			addr := net.JoinHostPort(ip.String(), "53")
			if _, ok := seen[addr]; ok {
				continue
			}
			seen[addr] = struct{}{}
			out = append(out, addr)
		}
	}
	return out
}
