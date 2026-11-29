package cli

import (
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

// TestExampleContract 覆盖 --help 七条示例（设计文档 §2.4 / conventions §6）。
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
		if env.Tool != "exitx" || env.Command != "exitx" || env.Version != "0.4.2" || !env.OK {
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

	t.Run("example4_last_lastexitcode_1", func(t *testing.T) {
		t.Setenv(core.EnvLastExit, "1")
		out, errb, exit := runCLI("last")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "general_error") {
			t.Errorf("stdout 应含 general_error：%q", out)
		}
		if !strings.Contains(out, "ERROR_INVALID_FUNCTION") {
			t.Errorf("stdout 应含 Win32：%q", out)
		}

		js, _, exit := runCLI("--json", "last")
		if exit != core.ExitOK {
			t.Fatalf("json exit=%d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(js), &env); err != nil {
			t.Fatal(err)
		}
		if env.Command != core.CommandLast || env.Version != "0.4.2" || !env.OK || env.Result == nil || env.Result.Input != "1" {
			t.Fatalf("envelope=%+v", env)
		}
	})

	t.Run("example5_last_unset", func(t *testing.T) {
		t.Setenv(core.EnvLastExit, "placeholder")
		if err := os.Unsetenv(core.EnvLastExit); err != nil {
			t.Fatal(err)
		}
		out, errb, exit := runCLI("last")
		if exit != core.ExitInvalidInput {
			t.Fatalf("应 3，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(errb, "LASTEXITCODE") {
			t.Errorf("stderr 应说明 LASTEXITCODE：%q", errb)
		}

		js, _, exit := runCLI("--json", "last")
		if exit != core.ExitInvalidInput {
			t.Fatalf("json exit=%d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(js), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Command != core.CommandLast || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNoLast {
			t.Fatalf("envelope=%+v", env)
		}
	})

	t.Run("example6_run_exit_1", func(t *testing.T) {
		args := append([]string{"run", "--"}, exitOneArgv()...)
		out, errb, exit := runCLI(args...)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "命令：") || !strings.Contains(out, "退出码：1") {
			t.Errorf("应含命令/退出码头：%q", out)
		}
		if !strings.Contains(out, "general_error") {
			t.Errorf("stdout 应含 general_error：%q", out)
		}
		if !strings.Contains(out, "ERROR_INVALID_FUNCTION") {
			t.Errorf("stdout 应含 Win32：%q", out)
		}
	})

	t.Run("example7_json_run_exit_1", func(t *testing.T) {
		args := append([]string{"--json", "run", "--"}, exitOneArgv()...)
		out, errb, exit := runCLI(args...)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != core.CommandRun || env.Version != "0.4.2" || env.Error != nil || env.Result == nil {
			t.Fatalf("envelope=%+v", env)
		}
		if env.Result.Code == nil || *env.Result.Code != 1 || env.Result.Input != "1" {
			t.Fatalf("code/input=%+v", env.Result)
		}
		if len(env.Result.Argv) == 0 {
			t.Fatalf("argv 应非空：%+v", env.Result.Argv)
		}
		found := false
		for _, m := range env.Result.Matches {
			if m.Name == "general_error" {
				found = true
			}
		}
		if !found {
			t.Fatalf("应含 general_error：%+v", env.Result.Matches)
		}
	})
}
