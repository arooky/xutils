package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

// TestExampleContract 覆盖 --help 三条示例（设计文档 §2.4 / conventions §6）。
func TestExampleContract(t *testing.T) {
	t.Run("example1_127", func(t *testing.T) {
		out, errb, exit := runCLI("127")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "command_not_found") {
			t.Errorf("stdout 应含 command_not_found：%q", out)
		}
		if !strings.Contains(out, "0x7F") {
			t.Errorf("stdout 应含 hex：%q", out)
		}
	})

	t.Run("example2_json_ntstatus", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "0xC0000005")
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "exitx" || env.Command != "exitx" || env.Version != "0.2.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		found := false
		for _, m := range env.Result.Matches {
			if m.Domain == "ntstatus" && m.Name == "STATUS_ACCESS_VIOLATION" {
				found = true
			}
		}
		if !found {
			t.Fatalf("应含 STATUS_ACCESS_VIOLATION：%+v", env.Result.Matches)
		}
	})

	t.Run("example3_domain_posix_1", func(t *testing.T) {
		out, errb, exit := runCLI("--domain", "posix", "1")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "general_error") {
			t.Errorf("stdout 应含 general_error：%q", out)
		}
		if strings.Contains(out, "ERROR_INVALID_FUNCTION") || strings.Contains(out, "Windows Win32") {
			t.Errorf("不应含 Win32：%q", out)
		}
	})
}
