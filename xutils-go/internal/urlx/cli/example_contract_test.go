package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
	"github.com/xutils/xutils-go/internal/urlx/output"
)

// TestExampleContract 覆盖 --help 两条示例（设计文档 §2.4 / conventions §6）。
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
		if env.Tool != "urlx" || env.Command != "urlx" || env.Version != "0.1.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Host != "example.com" || env.Result.Path != "/search" {
			t.Fatalf("result=%+v", env.Result)
		}
		if len(env.Result.Query) != 1 || env.Result.Query[0].Value != "xutils" {
			t.Fatalf("query=%+v", env.Result.Query)
		}
	})
}
