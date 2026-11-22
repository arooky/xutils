package core

import (
	"net/url"
	"strings"
	"testing"
)

// 标准库先负责 URI/zone 语法，IDNA 仅映射注册名；显式空端口也是 Host 后缀。
func TestIDNAEmptyPortPreserved(t *testing.T) {
	for _, suffix := range []string{"", ":", ":443", ":8443"} {
		for _, normalize := range []bool{false, true} {
			raw := "https://例子.com" + suffix + "/?q=a+b#f"
			u, err := url.Parse(raw)
			if err != nil {
				t.Fatal(err)
			}
			u.Host = "xn--fsqu00a.com" + suffix
			want := u.String()
			if normalize && suffix == ":443" {
				want = strings.Replace(want, ":443", "", 1)
			}
			out := ParseWith(raw, normalize)
			if out.ExitCode != ExitOK || out.Report == nil {
				t.Fatalf("%q: %+v", raw, out)
			}
			if out.Report.HostPort != u.Host || out.Report.Port != u.Port() || out.Report.Normalized != want {
				t.Fatalf("%q normalize=%v: %+v，期望 host_port=%q normalized=%q", raw, normalize, out.Report, u.Host, want)
			}
			joined := JoinWith(raw, "?q=new", normalize)
			wantJoin := strings.Replace(want, "?q=a+b#f", "?q=new", 1)
			if joined.ExitCode != ExitOK || joined.Join == nil || joined.Join.Resolved != wantJoin {
				t.Fatalf("join: %+v want=%q", joined, wantJoin)
			}
			set := SetWith(raw, []string{"q=new"}, normalize)
			wantSet := strings.Replace(want, "q=a+b", "q=new", 1)
			if set.ExitCode != ExitOK || set.Set == nil || set.Set.Href != wantSet {
				t.Fatalf("set: %+v want=%q", set, wantSet)
			}
		}
	}
}

func TestIPv6ZoneBypassesIDNA(t *testing.T) {
	for _, zone := range []string{"eth0", "中文", "xn--bad-", "xn--例子"} {
		for _, normalize := range []bool{false, true} {
			raw := "http://[fe80::1%25" + zone + "]:80/a?q=old"
			u, err := url.Parse(raw)
			if err != nil {
				t.Fatal(err)
			}
			want := u.String()
			if normalize {
				want = strings.Replace(want, "]:80", "]", 1)
			}
			out := ParseWith(raw, normalize)
			if out.ExitCode != ExitOK || out.Report == nil {
				t.Fatalf("%q: %+v", raw, out)
			}
			r := out.Report
			if r.HostPort != u.Host || r.Host != u.Hostname() || r.HostUnicode == nil || *r.HostUnicode != u.Hostname() || r.Normalized != want {
				t.Fatalf("zone=%q normalize=%v: %+v want=%q", zone, normalize, r, want)
			}
			joined := JoinWith(raw, "?q=new", normalize)
			set := SetWith(raw, []string{"q=new"}, normalize)
			want = strings.Replace(want, "q=old", "q=new", 1)
			if joined.ExitCode != ExitOK || joined.Join == nil || joined.Join.Resolved != want || joined.Join.HostUnicode == nil || *joined.Join.HostUnicode != u.Hostname() {
				t.Fatalf("join zone=%q: %+v", zone, joined)
			}
			if set.ExitCode != ExitOK || set.Set == nil || set.Set.Href != want || set.Set.HostUnicode == nil || *set.Set.HostUnicode != u.Hostname() {
				t.Fatalf("set zone=%q: %+v", zone, set)
			}
		}
	}
}
