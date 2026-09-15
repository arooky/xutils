package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/retryx/output"
)

// TestExampleContract 覆盖 --help 中 4 条示例的命令面（设计文档 §3.4 / conventions §6）。
// 计时数值不硬编码；用 helper 代替 curl/npm/false，断言结构与退出码。
func TestExampleContract(t *testing.T) {
	h := buildHelper(t)

	t.Run("example1_basic_retry", func(t *testing.T) {
		// 示例 1：默认 3 次、常数 1s —— 测试用 1ms 延迟避免拖慢，命令面仍为平坦 + --。
		_, errb, exit := runCLI([]string{"--delay", "1ms", "--", h, "-exit", "1", "-succeed-on", "2"})
		if exit != 0 {
			t.Fatalf("示例 1 应成功，exit=%d", exit)
		}
		if !strings.Contains(errb, "retryx: attempt 1/3 failed") {
			t.Errorf("示例 1 进度：%s", errb)
		}
	})

	t.Run("example2_exponential_jitter_timeout", func(t *testing.T) {
		out, _, exit := runCLI([]string{
			"--json", "--max-attempts", "5", "--delay", "1ms",
			"--backoff", "exponential", "--jitter", "--timeout", "30s",
			"--", h, "-exit", "0",
		})
		if exit != 0 {
			t.Fatalf("示例 2 应成功，exit=%d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || env.Result.Backoff != "exponential" || env.Result.AttemptsMax != 5 {
			t.Errorf("示例 2 result=%+v", env.Result)
		}
	})

	t.Run("example3_retry_on_exit_timeout_total", func(t *testing.T) {
		out, _, exit := runCLI([]string{
			"--json", "--retry-on-exit", "1,126", "--timeout-total", "60s",
			"--max-attempts", "1", "--", h, "-exit", "2",
		})
		if exit != 2 {
			t.Fatalf("白名单未命中应透传 2，得到 %d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || env.Result.AttemptsUsed != 1 {
			t.Errorf("示例 3 应立即结束：%+v", env.Result)
		}
	})

	t.Run("example4_json_false", func(t *testing.T) {
		out, _, exit := runCLI([]string{"--json", "--max-attempts", "2", "--delay", "1ms", "--", h, "-exit", "1"})
		if exit != 1 {
			t.Fatalf("示例 4 应透传 1，得到 %d", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "retryx" || env.Command != "retryx" || env.OK || env.Error == nil {
			t.Errorf("envelope 头部异常：%+v", env)
		}
		if env.Error.Code != "retries_exhausted" {
			t.Errorf("error.code=%q", env.Error.Code)
		}
		if env.Result == nil || env.Result.AttemptsUsed != 2 || env.Result.FinalExitCode != 1 {
			t.Errorf("result=%+v", env.Result)
		}
	})
}
