package core

import "testing"

// 冻结 Lookup 的映射、规范化和上下文拒绝边界，避免依赖升级悄悄改变既有 URL 契约。
func TestIDNADependencyCompatibility(t *testing.T) {
	for _, tc := range []struct {
		name, input, ascii, unicode string
	}{
		{"变音字母", "bücher.example", "xn--bcher-kva.example", "bücher.example"},
		{"分解组合字符", "bu\u0308cher.example", "xn--bcher-kva.example", "bücher.example"},
		{"非过渡映射", "faß.de", "xn--fa-hia.de", "faß.de"},
		{"全角字符和句点", "ｅｘａｍｐｌｅ．ｃｏｍ", "example.com", "example.com"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			raw := "https://" + tc.input + ":8443/p?q=a+b#f"
			want := "https://" + tc.ascii + ":8443/p?q=a+b#f"
			parsed := Parse(raw)
			if parsed.ExitCode != ExitOK || parsed.Report == nil {
				t.Fatalf("parse: %+v", parsed)
			}
			r := parsed.Report
			if r.Input != raw || r.Host != tc.ascii || r.HostUnicode == nil || *r.HostUnicode != tc.unicode || r.Normalized != want {
				t.Fatalf("映射结果不符: %+v", r)
			}
			joined := Join(raw, "?q=new")
			if joined.ExitCode != ExitOK || joined.Join == nil || joined.Join.Resolved != "https://"+tc.ascii+":8443/p?q=new" || joined.Join.HostUnicode == nil || *joined.Join.HostUnicode != tc.unicode {
				t.Fatalf("join: %+v", joined)
			}
			set := Set(raw, []string{"q=new"})
			if set.ExitCode != ExitOK || set.Set == nil || set.Set.Href != "https://"+tc.ascii+":8443/p?q=new#f" || set.Set.HostUnicode == nil || *set.Set.HostUnicode != tc.unicode {
				t.Fatalf("set: %+v", set)
			}
		})
	}
	for _, host := range []string{"a\u200d.example", "aא.example", "\u0301a.example"} {
		t.Run("拒绝_"+host, func(t *testing.T) {
			raw := "https://" + host + "/"
			for name, out := range map[string]Outcome{"parse": Parse(raw), "join": Join(raw, "child"), "set": Set(raw, []string{"q=x"})} {
				if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
					t.Fatalf("%s 应按既有输入错误拒绝: %+v", name, out)
				}
			}
		})
	}
}
