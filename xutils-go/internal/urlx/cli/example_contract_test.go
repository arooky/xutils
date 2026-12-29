package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
	"github.com/xutils/xutils-go/internal/urlx/output"
)

// TestExampleContract 覆盖 --help 的十一条业务示例，补全由 TestCompletionCLI 覆盖（设计文档 §2.7 / conventions §6）。
func TestExampleContract(t *testing.T) {
	t.Run("example1_https_components", func(t *testing.T) {
		out, errb, exit := runCLI("https://user@example.com:8443/api?a=1#result")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		for _, want := range []string{
			"scheme: https",
			"user: user",
			"host: example.com",
			"port: 8443",
			"path: /api",
			"  a = 1",
			"fragment: result",
		} {
			if !strings.Contains(out, want) {
				t.Errorf("stdout 应含 %q：%q", want, out)
			}
		}
	})

	t.Run("example2_json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "https://example.com/search?q=xutils")
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.12.1" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		r := parseResult(t, env)
		if r.Host != "example.com" || r.Path != "/search" {
			t.Fatalf("result=%+v", r)
		}
		if r.HostUnicode == nil || *r.HostUnicode != "example.com" {
			t.Fatalf("host_unicode=%v", r.HostUnicode)
		}
		if len(r.Query) != 1 || r.Query[0].Value != "xutils" {
			t.Fatalf("query=%+v", r.Query)
		}
	})

	t.Run("example3_encode_chinese", func(t *testing.T) {
		out, errb, exit := runCLI("encode", "中文 文件.txt")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt"
		if strings.TrimSpace(out) != want {
			t.Fatalf("stdout=%q 期望 %q", out, want)
		}
	})

	t.Run("example4_join_relative", func(t *testing.T) {
		out, errb, exit := runCLI("join", "https://example.com/api/", "../users")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "https://example.com/users"
		if strings.TrimSpace(out) != want {
			t.Fatalf("stdout=%q 期望 %q", out, want)
		}
	})

	t.Run("example5_set_query", func(t *testing.T) {
		out, errb, exit := runCLI("set", "https://example.com/search?q=old", "q=xutils")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "https://example.com/search?q=xutils"
		if strings.TrimSpace(out) != want {
			t.Fatalf("stdout=%q 期望 %q", out, want)
		}
	})

	t.Run("example6_chinese_idn", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "https://例子.com/")
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.12.1" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		r := parseResult(t, env)
		if r.Host != "xn--fsqu00a.com" || r.Normalized != "https://xn--fsqu00a.com/" {
			t.Fatalf("result=%+v", r)
		}
		if r.HostUnicode == nil || *r.HostUnicode != "例子.com" {
			t.Fatalf("host_unicode=%v", r.HostUnicode)
		}
	})

	t.Run("example7_normalize_strip_443", func(t *testing.T) {
		out, errb, exit := runCLI("--normalize", "-q", "https://example.com:443/a")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "https://example.com/a"
		if strings.TrimSpace(out) != want {
			t.Fatalf("stdout=%q 期望 %q", out, want)
		}
		if strings.Contains(out, ":443") {
			t.Fatalf("stdout 不应含 :443：%q", out)
		}
	})

	t.Run("example8_alabel_tounicode", func(t *testing.T) {
		out, errb, exit := runCLI("https://xn--fsqu00a.com/")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "host: xn--fsqu00a.com (例子.com)"
		if !strings.Contains(out, want) {
			t.Fatalf("stdout 应含 %q：%q", want, out)
		}
	})

	t.Run("example9_stdin_two_urls", func(t *testing.T) {
		in := strings.NewReader("https://example.com/\nhttps://example.org/\n")
		out, errb, exit := runCLIStdin(in, "-")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "host: example.com") || !strings.Contains(out, "host: example.org") {
			t.Fatalf("应含两条分量块：%q", out)
		}
		if !strings.Contains(out, "scheme: https") {
			t.Fatalf("应与单次 parse 相同分量块：%q", out)
		}
	})

	t.Run("example10_stdin_jsonl", func(t *testing.T) {
		in := strings.NewReader("https://example.com/\nhttps://example.org/\n")
		out, errb, exit := runCLIStdin(in, "--json", "-")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out)[0] == '[' {
			t.Fatalf("禁止包成数组：%s", out)
		}
		envs := decodeJSONL(t, out)
		if len(envs) != 2 {
			t.Fatalf("应两行 envelope，得到 %d：%s", len(envs), out)
		}
		for i, env := range envs {
			if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.12.1" || !env.OK {
				t.Errorf("envelope[%d] 头部：%+v", i, env)
			}
			if env.Error != nil || env.Result == nil {
				t.Fatalf("envelope[%d] result/error：%+v %+v", i, env.Result, env.Error)
			}
		}
		r0 := parseResult(t, envs[0])
		r1 := parseResult(t, envs[1])
		if r0.Host != "example.com" || r1.Host != "example.org" {
			t.Fatalf("hosts=%q %q", r0.Host, r1.Host)
		}
	})

	t.Run("example11_parse_set_flag", func(t *testing.T) {
		out, errb, exit := runCLI("https://example.com/search?q=old", "--set", "q=xutils")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := "https://example.com/search?q=xutils"
		if strings.TrimSpace(out) != want {
			t.Fatalf("stdout=%q 期望 %q", out, want)
		}
		verbOut, _, verbExit := runCLI("set", "https://example.com/search?q=old", "q=xutils")
		if verbExit != core.ExitOK {
			t.Fatalf("动词 set 应 0，得到 %d", verbExit)
		}
		if strings.TrimSpace(out) != strings.TrimSpace(verbOut) {
			t.Fatalf("parse --set 与动词 set 的 href 应相同：%q vs %q", out, verbOut)
		}
	})
}
