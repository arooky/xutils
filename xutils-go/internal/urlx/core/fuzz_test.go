package core

import (
	"net/url"
	"strings"
	"testing"
)

func FuzzParseNoPanic(f *testing.F) {
	for _, s := range []string{
		"https://example.com/",
		"https://user:s3cret@example.com:8443/a?b=1&c=2#f",
		"http://[::1]:80/x",
		"http://[fe80::1%25eth0]:80/",
		"https://例子.com/",
		"/api?x=1&x=2",
		"http://[",
		"http://ex ample.com",
		"",
		"mailto:a@b",
		"https://example.com/?q=a+b&flag&p=%2f",
		"https://example.com/?q=%zz",
		"https://Example.COM/",
		"-",
		"https://example.com/#a%zz",
	} {
		f.Add(s)
	}
	f.Fuzz(func(t *testing.T, raw string) {
		off := ParseWith(raw, false)
		on := ParseWith(raw, true)
		if off.ExitCode != on.ExitCode {
			t.Fatalf("normalize 不应改变退出码 off=%d on=%d raw=%q", off.ExitCode, on.ExitCode, raw)
		}
		if off.ExitCode == ExitOK {
			if off.Report == nil || on.Report == nil || off.Report.Query == nil || on.Report.Query == nil {
				t.Fatalf("成功却缺报告 %+v %+v", off, on)
			}
			if off.Report.Port != on.Report.Port || off.Report.HostPort != on.Report.HostPort ||
				off.Report.Path != on.Report.Path || off.Report.Fragment != on.Report.Fragment ||
				off.Report.User != on.Report.User || off.Report.Password != on.Report.Password ||
				off.Report.RawQuery != on.Report.RawQuery || off.Report.Host != on.Report.Host ||
				off.Report.Scheme != on.Report.Scheme {
				t.Fatalf("normalize 改了分量 off=%+v on=%+v", off.Report, on.Report)
			}
			if off.Report.HostUnicode != nil && *off.Report.HostUnicode != off.Report.Host {
				if !strings.Contains(strings.ToLower(off.Report.Host), "xn--") {
					t.Fatalf("非 A-label 的 host_unicode 应等于 host：%q vs %q", *off.Report.HostUnicode, off.Report.Host)
				}
			}
			return
		}
		if off.ExitCode != ExitInvalidInput || off.Err == nil || off.Report != nil {
			t.Fatalf("失败形态 %+v", off)
		}
	})
}

func FuzzCodecRoundTrip(f *testing.F) {
	for _, s := range []string{
		"中文 文件.txt",
		"a+b",
		"a/b",
		"%20",
		"%zz",
		"%00",
		" ",
		"-",
		"",
		"https://user:s3cret@example.com/%ZZ",
	} {
		f.Add(s)
	}
	f.Fuzz(func(t *testing.T, s string) {
		enc := Encode(s)
		dec := Decode(s)
		if s == "" {
			if enc.ExitCode != ExitInvalidInput || dec.ExitCode != ExitInvalidInput {
				t.Fatalf("空串应为 3 enc=%+v dec=%+v", enc, dec)
			}
			return
		}
		if enc.ExitCode != ExitOK || enc.Codec == nil || enc.Codec.Output != url.PathEscape(s) {
			t.Fatalf("encode %+v", enc)
		}
		if strings.IndexByte(s, 0) >= 0 {
			back := Decode(enc.Codec.Output)
			if back.ExitCode != ExitInvalidInput {
				t.Fatalf("含 NUL 的编码结果应拒绝 %+v", back)
			}
		} else {
			back := Decode(enc.Codec.Output)
			if back.ExitCode != ExitOK || back.Codec == nil || back.Codec.Output != s {
				t.Fatalf("encode/decode 往返 %q → %q → %+v", s, enc.Codec.Output, back)
			}
		}
		if dec.ExitCode == ExitOK {
			if dec.Codec == nil || strings.IndexByte(dec.Codec.Output, 0) >= 0 {
				t.Fatalf("成功解码不得含 NUL %+v", dec)
			}
			re := Encode(dec.Codec.Output)
			again := Decode(re.Codec.Output)
			if again.ExitCode != ExitOK || again.Codec.Output != dec.Codec.Output {
				t.Fatalf("解码域往返 %q → %q", s, dec.Codec.Output)
			}
			return
		}
		if dec.Err == nil || dec.ExitCode != ExitInvalidInput {
			t.Fatalf("decode 失败形态 %+v", dec)
		}
	})
}

func FuzzSetPreservesUntouched(f *testing.F) {
	f.Add("https://example.com/?q=a+b&flag&p=%2f", "page", "1")
	f.Add("https://user:s3cret@example.com/search?q=old#top", "q", "a b")
	f.Add("http://[", "a", "b")
	f.Add("", "a", "b")
	f.Add("https://example.com/?%61=1&b=2", "a", "9")
	f.Fuzz(func(t *testing.T, raw, key, val string) {
		out := Set(raw, []string{key + "=" + val})
		if strings.Contains(key, "=") || key == "" {
			return
		}
		if out.ExitCode != ExitOK {
			return
		}
		if out.Set == nil {
			t.Fatal("成功却无报告")
		}
		orig := Parse(raw)
		if orig.ExitCode != ExitOK || orig.Report == nil {
			t.Fatal("set 成功但 parse 失败")
		}
		again := Parse(out.Set.Href)
		if again.ExitCode != ExitOK || again.Report == nil {
			t.Fatalf("href 应可再解析 %q", out.Set.Href)
		}
		found := false
		for _, seg := range splitQuerySegments(again.Report.RawQuery) {
			if seg.key == key && seg.val == val {
				found = true
				break
			}
		}
		if !found {
			t.Fatalf("缺少重写项 %q=%q in %q", key, val, again.Report.RawQuery)
		}
		got := strings.Split(again.Report.RawQuery, "&")
		for _, seg := range splitQuerySegments(orig.Report.RawQuery) {
			if seg.key == key {
				continue
			}
			if !containsExact(got, seg.raw) {
				t.Fatalf("未保留 %q in %v", seg.raw, got)
			}
		}
		if again.Report.Fragment != orig.Report.Fragment ||
			again.Report.User != orig.Report.User ||
			again.Report.Password != orig.Report.Password {
			t.Fatalf("fragment/userinfo 应保留 href=%q orig=%+v again=%+v", out.Set.Href, orig.Report, again.Report)
		}
	})
}

func containsExact(parts []string, want string) bool {
	for _, p := range parts {
		if p == want {
			return true
		}
	}
	return false
}
