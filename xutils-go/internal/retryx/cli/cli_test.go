package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/core"
	"github.com/xutils/xutils-go/internal/retryx/output"
)

func TestRun_Version(t *testing.T) {
	out, errb, exit := runCLI([]string{"--version"})
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%s", exit, errb)
	}
	if strings.TrimSpace(out) != "retryx 0.3.1" {
		t.Errorf("--version = %q", out)
	}
	if errb != "" {
		t.Errorf("version 不应写 stderr：%q", errb)
	}
}

func TestRun_Help(t *testing.T) {
	out, _, exit := runCLI([]string{"--help"})
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	for _, needle := range []string{
		"retryx —",
		"用法：",
		"retryx -- curl -sf https://example.com/health",
		"retryx --max-attempts 5 --delay 2s --backoff exponential --jitter --timeout 30s -- npm run build",
		"retryx --retry-on-exit 1,126 --timeout-total 60s -- ./flaky-script.sh",
		"retryx --json --max-attempts 2 --delay 500ms -- false",
		"retryx --jitter --seed 1 --max-attempts 3 --delay 200ms -- false",
		"--seed",
		"退出码：",
	} {
		if !strings.Contains(out, needle) {
			t.Errorf("help 缺少 %q", needle)
		}
	}
}

func TestRun_MissingDashDash(t *testing.T) {
	_, errb, exit := runCLI([]string{"--max-attempts", "1", "true"})
	if exit != 2 {
		t.Fatalf("缺少 -- 应为 2，得到 %d stderr=%s", exit, errb)
	}
	if !strings.Contains(errb, "--") {
		t.Errorf("stderr 应提示 --：%s", errb)
	}
}

func TestRun_UnknownFlag(t *testing.T) {
	_, _, exit := runCLI([]string{"--bogus", "--", "true"})
	if exit != 2 {
		t.Fatalf("未知 flag 应为 2，得到 %d", exit)
	}
}

func TestRun_MaxAttemptsZero(t *testing.T) {
	_, _, exit := runCLI([]string{"--max-attempts", "0", "--", "true"})
	if exit != 2 {
		t.Fatalf("--max-attempts 0 应为 2，得到 %d", exit)
	}
}

func TestRun_BadDelay(t *testing.T) {
	out, errb, exit := runCLI([]string{"--json", "--delay", "notaduration", "--", "true"})
	if exit != 3 {
		t.Fatalf("非法 duration 应为 3，得到 %d stderr=%s", exit, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatalf("json：%v %s", err, out)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidInput || env.Result != nil {
		t.Errorf("envelope：%+v", env)
	}
}

func TestRun_BadBackoff(t *testing.T) {
	_, _, exit := runCLI([]string{"--backoff", "fib", "--", "true"})
	if exit != 2 {
		t.Fatalf("非法 backoff 应为 2，得到 %d", exit)
	}
}

func TestRun_BadRegex(t *testing.T) {
	_, _, exit := runCLI([]string{"--retry-on-stderr", "[", "--", "true"})
	if exit != 3 {
		t.Fatalf("非法正则应为 3，得到 %d", exit)
	}
}

func TestRun_ExitCodePassthrough(t *testing.T) {
	h := buildHelper(t)
	out, _, exit := runCLI([]string{"-q", "--", h, "-echo-args", "-exit", "0", "payload-line"})
	if exit != 0 || !strings.Contains(out, "payload-line") || strings.Contains(out, "retryx:") {
		t.Fatalf("人类轨应透传命令 stdout：exit=%d out=%q", exit, out)
	}
	for _, code := range []int{4, 5, 42} {
		_, _, exit := runCLI([]string{"-n", "1", "--", h, "-exit", strconv.Itoa(code)})
		if exit != code {
			t.Errorf("退出码 %d 被改写为 %d", code, exit)
		}
	}

	notExe := filepath.Join(t.TempDir(), "not-a-binary.txt")
	if err := os.WriteFile(notExe, []byte("not a binary"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(notExe, 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI([]string{"--json", "-n", "1", "--", notExe})
	if exit != 126 {
		t.Fatalf("找到但无法执行应为 126，得到 %d stderr=%s stdout=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code == core.CodeCommandNotFound || env.Result == nil || env.Result.FinalExitCode != 126 {
		t.Fatalf("126 不得套成 command_not_found/4/5：exit=%d env=%+v err=%v", exit, env.Result, env.Error)
	}
}

func TestRun_CommandNotFound(t *testing.T) {
	out, errb, exit := runCLI([]string{"--json", "--", "nonexist-retryx-cmd-xyz"})
	if exit != 127 {
		t.Fatalf("应为 127，得到 %d stderr=%s", exit, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
		t.Errorf("envelope：ok=%v result=%v err=%v", env.OK, env.Result, env.Error)
	}
}

func TestRun_SuccessFirstTry(t *testing.T) {
	h := buildHelper(t)
	out, errb, exit := runCLI([]string{"--max-attempts", "3", "--", h, "-exit", "0"})
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%s", exit, errb)
	}
	if strings.Contains(out, "retryx:") {
		t.Errorf("进度不得出现在 stdout：%q", out)
	}
	if !strings.Contains(errb, "succeeded") {
		t.Errorf("stderr 应有成功进度：%q", errb)
	}
}

func TestRun_QuietSuppressesProgress(t *testing.T) {
	h := buildHelper(t)
	_, errb, exit := runCLI([]string{"-q", "--", h, "-exit", "0"})
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(errb, "retryx:") {
		t.Errorf("-q 应抑制进度：%q", errb)
	}
}

func TestRun_RetryThenSuccess(t *testing.T) {
	h := buildHelper(t)
	_, errb, exit := runCLI([]string{"-n", "3", "--delay", "1ms", "--", h, "-exit", "1", "-succeed-on", "2"})
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%s", exit, errb)
	}
	if !strings.Contains(errb, "attempt 1/3 failed") || !strings.Contains(errb, "attempt 2/3 succeeded") {
		t.Errorf("进度异常：%s", errb)
	}
}

func TestRun_ExhaustedJSON(t *testing.T) {
	h := buildHelper(t)
	out, errb, exit := runCLI([]string{"--json", "-n", "2", "--delay", "1ms", "--", h, "-exit", "7"})
	if exit != 7 {
		t.Fatalf("应透传 7，得到 %d stderr=%s", exit, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeRetriesExhausted {
		t.Errorf("envelope err=%v", env.Error)
	}
	if env.Result == nil || env.Result.AttemptsUsed != 2 || env.Result.FinalExitCode != 7 {
		t.Errorf("result=%+v", env.Result)
	}
	if env.Result.Backoff != "constant" || len(env.Result.History) != 2 {
		t.Errorf("history=%+v", env.Result.History)
	}
	for _, rec := range env.Result.History {
		if rec.DurationMs < 0 || rec.DelayBeforeMs < 0 {
			t.Errorf("耗时为负：%+v", rec)
		}
	}
	if env.Result.History[0].DelayBeforeMs != 0 {
		t.Errorf("首次 delay_before 应为 0")
	}
	if strings.Contains(errb, "retryx: attempt") {
		t.Errorf("--json 应抑制进度：%q", errb)
	}
}

func TestRun_BackoffStrategies(t *testing.T) {
	h := buildHelper(t)
	for _, b := range []string{"constant", "linear", "exponential"} {
		t.Run(b, func(t *testing.T) {
			out, _, exit := runCLI([]string{"--json", "-n", "1", "--backoff", b, "--", h, "-exit", "0"})
			if exit != 0 {
				t.Fatalf("exit=%d", exit)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatal(err)
			}
			if env.Result == nil || env.Result.Backoff != b {
				t.Errorf("backoff=%v", env.Result)
			}
		})
	}
}

func TestRun_FailOnExit(t *testing.T) {
	h := buildHelper(t)
	out, _, exit := runCLI([]string{"--json", "-n", "5", "--fail-on-exit", "7", "--delay", "1ms", "--", h, "-exit", "7"})
	if exit != 7 {
		t.Fatalf("exit=%d", exit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeFailOnTriggered {
		t.Errorf("err=%v", env.Error)
	}
	if env.Result.AttemptsUsed != 1 {
		t.Errorf("used=%d", env.Result.AttemptsUsed)
	}
}

func TestRun_RetryOnStderr_CRLFAndLF(t *testing.T) {
	h := buildHelper(t)
	for _, crlf := range []bool{false, true} {
		name := "lf"
		args := []string{"-n", "2", "--delay", "1ms", "--retry-on-stderr", "limited", "--", h, "-exit", "0", "-stderr", "rate limited", "-succeed-on", "2"}
		if crlf {
			name = "crlf"
			args = []string{"-n", "2", "--delay", "1ms", "--retry-on-stderr", "limited", "--", h, "-exit", "0", "-stderr", "rate limited", "-crlf", "-succeed-on", "2"}
		}
		t.Run(name, func(t *testing.T) {
			_, errb, exit := runCLI(args)
			if exit != 0 {
				t.Fatalf("exit=%d stderr=%s", exit, errb)
			}
		})
	}
}

func TestRun_TimeoutKills(t *testing.T) {
	h := buildHelper(t)
	start := time.Now()
	out, errb, exit := runCLI([]string{"-n", "1", "--timeout", "200ms", "--", h, "-hang"})
	if time.Since(start) > 5*time.Second {
		t.Fatal("超时未在合理时间内返回")
	}
	if exit != 124 {
		t.Fatalf("单次超时耗尽应为 124，得到 %d stdout=%q stderr=%q", exit, out, errb)
	}
}

func TestRun_TimeoutTotal(t *testing.T) {
	h := buildHelper(t)
	start := time.Now()
	out, _, exit := runCLI([]string{"--json", "-n", "5", "--delay", "1s", "--timeout-total", "250ms", "--", h, "-exit", "1"})
	if time.Since(start) > 5*time.Second {
		t.Fatal("全局超时过慢")
	}
	if exit != 124 {
		t.Fatalf("全局超时应为 124，得到 %d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeTimeout {
		t.Errorf("err=%v", env.Error)
	}
}

func TestRun_EnvInjection(t *testing.T) {
	h := buildHelper(t)
	out, _, exit := runCLI([]string{"-q", "--", h, "-echo-env", "-exit", "0"})
	if exit != 0 {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, "RETRYX_ATTEMPT=1") || !strings.Contains(out, "RETRYX_MAX_ATTEMPTS=3") {
		t.Errorf("环境未注入：%s", out)
	}
}

func TestRun_PathArgs(t *testing.T) {
	h := buildHelper(t)
	slash := filepath.ToSlash("dir/sub")
	out, _, exit := runCLI([]string{"-q", "--", h, "-echo-args", "-exit", "0", slash})
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(out, slash) {
		t.Errorf("正斜杠参数未透传：%q", out)
	}
	if runtime.GOOS == "windows" {
		win := `dir\sub`
		out2, _, exit2 := runCLI([]string{"-q", "--", h, "-echo-args", "-exit", "0", win})
		if exit2 != 0 || !strings.Contains(out2, win) {
			t.Errorf("反斜杠参数未透传：exit=%d out=%q", exit2, out2)
		}
	}
}

func TestRun_NoColorFlag(t *testing.T) {
	h := buildHelper(t)
	var out, errb strings.Builder
	// 使用真实 Run 并声称 TTY，以验证 --no-color 优先。
	exit := Run([]string{"--no-color", "--", h, "-exit", "0"}, &out, &errb, true)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(errb.String(), "\033[") {
		t.Errorf("--no-color 仍含 ANSI：%q", errb.String())
	}
}

func TestRun_NoColorEnv(t *testing.T) {
	h := buildHelper(t)
	t.Setenv("NO_COLOR", "1")
	var out, errb strings.Builder
	exit := Run([]string{"--", h, "-exit", "0"}, &out, &errb, true)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(errb.String(), "\033[") {
		t.Errorf("NO_COLOR 仍含 ANSI：%q", errb.String())
	}
}

func TestRun_JSONRedirectsCommandStdout(t *testing.T) {
	h := buildHelper(t)
	out, errb, exit := runCLI([]string{"--json", "--", h, "-echo-args", "-exit", "0", "hello"})
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(out, "hello") {
		t.Errorf("命令 stdout 不得进入 JSON stdout：%s", out)
	}
	if !strings.Contains(errb, "hello") {
		t.Errorf("命令 stdout 应改走 stderr：%s", errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK {
		t.Errorf("ok=%v", env.OK)
	}
}

func TestRun_VerboseAndQuietPriority(t *testing.T) {
	h := buildHelper(t)
	_, errb, exit := runCLI([]string{"-q", "-vv", "--delay", "1ms", "-n", "2", "--", h, "-exit", "1"})
	if exit != 1 {
		t.Fatalf("exit=%d", exit)
	}
	if strings.Contains(errb, "retryx:") {
		t.Errorf("-q 优先于 -v：%q", errb)
	}
}

func TestParseExitList(t *testing.T) {
	got, err := parseExitList("--retry-on-exit", "1, 126")
	if err != nil || len(got) != 2 || got[0] != 1 || got[1] != 126 {
		t.Fatalf("got=%v err=%v", got, err)
	}
	if _, err := parseExitList("--fail-on-exit", "x"); err == nil {
		t.Fatal("非法列表应失败")
	}
}

func TestColorFromPriority(t *testing.T) {
	if colorFrom(true, true) {
		t.Fatal("--no-color 应禁用")
	}
	t.Run("env", func(t *testing.T) {
		t.Setenv("NO_COLOR", "1")
		if colorFrom(false, true) {
			t.Fatal("NO_COLOR 应禁用")
		}
	})
	t.Run("empty_env_tty", func(t *testing.T) {
		t.Setenv("NO_COLOR", "")
		if colorFrom(false, false) {
			t.Fatal("非 TTY 应禁用")
		}
		if !colorFrom(false, true) {
			t.Fatal("TTY 且无 flag/env 应启用")
		}
	})
}
