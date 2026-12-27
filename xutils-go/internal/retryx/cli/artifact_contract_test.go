package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/core"
)

// 仅显式指定优化产物时执行；不会以临时go build冒充发布产物。
func TestArtifact_CompleteContract(t *testing.T) {
	if os.Getenv("RETRYX_TEST_BINARY") == "" {
		t.Skip("须由发布门禁显式指定 RETRYX_TEST_BINARY")
	}
	bin, h := buildRetryx(t), buildHelper(t)
	run := func(t *testing.T, code int, args ...string) ([]byte, []byte) {
		t.Helper()
		out, errb, got := runRetryxBounded(t, stderrOverlongDeadline, bin, args...)
		t.Logf("产物=%s argv=%q exit=%d stdout_bytes=%d stderr_bytes=%d", bin, args, got, len(out), len(errb))
		if got != code {
			t.Fatalf("exit=%d want=%d stdout=%s stderr=%s", got, code, out, errb)
		}
		return out, errb
	}
	t.Run("三退避及封顶", func(t *testing.T) {
		for _, strategy := range []string{"constant", "linear", "exponential"} {
			t.Run(strategy, func(t *testing.T) {
				out, _ := run(t, 7, "--json", "-n", "4", "-d", "10ms", "-b", strategy, "--max-delay", "25ms", "--", h, "-exit", "7")
				e := decodeEnvelope(t, out)
				want := map[string][]float64{"constant": {0, 10, 10, 10}, "linear": {0, 10, 20, 25}, "exponential": {0, 10, 20, 25}}[strategy]
				if !sameFloats(delayBefores(t, string(out)), want) || e.Result.AttemptsUsed != 4 || e.Error.Code != "retries_exhausted" {
					t.Fatalf("退避=%+v", e)
				}
			})
		}
	})
	t.Run("白黑名单与stderr独立判定", func(t *testing.T) {
		for _, tc := range []struct {
			name           string
			flags          []string
			child          []string
			code, attempts int
			machine        string
		}{
			{"成功", nil, []string{"-exit", "0"}, 0, 1, ""},
			{"白名单中", []string{"--retry-on-exit", "7"}, []string{"-exit", "7"}, 7, 3, "retries_exhausted"},
			{"白名单未中", []string{"--retry-on-exit", "1"}, []string{"-exit", "7"}, 7, 1, "not_retryable"},
			{"黑名单否决匹配", []string{"--retry-on-exit", "7", "--fail-on-exit", "7", "--retry-on-stderr", "limited"}, []string{"-exit", "7", "-stderr", "limited"}, 7, 1, "fail_on_triggered"},
			{"stderr成功码仍重试", []string{"--retry-on-stderr", "limited"}, []string{"-exit", "0", "-stderr", "limited", "-succeed-on", "2"}, 0, 2, ""},
			{"stderr白名单外仍重试", []string{"--retry-on-exit", "1", "--retry-on-stderr", "limited"}, []string{"-exit", "7", "-stderr", "limited", "-succeed-on", "2"}, 0, 2, ""},
		} {
			t.Run(tc.name, func(t *testing.T) {
				args := append([]string{"--json", "-n", "3", "-d", "1ms"}, tc.flags...)
				args = append(args, "--", h)
				args = append(args, tc.child...)
				out, _ := run(t, tc.code, args...)
				e := decodeEnvelope(t, out)
				if e.Result.AttemptsUsed != tc.attempts || e.Result.FinalExitCode != tc.code {
					t.Fatalf("结果=%+v", e)
				}
				if tc.machine == "" {
					if e.Error != nil {
						t.Fatal(e.Error)
					}
				} else if e.Error == nil || e.Error.Code != tc.machine {
					t.Fatalf("error=%+v", e.Error)
				}
			})
		}
	})
	t.Run("种子spawn前拒绝", func(t *testing.T) {
		for i, flags := range [][]string{{"--seed", "1"}, {"--jitter", "--seed="}, {"--jitter", "--seed", "1", "--seed", "1"}, {"--jitter", "--seed", "-1"}, {"--jitter", "--seed", "+1"}, {"--jitter", "--seed", "0x10"}, {"--jitter", "--seed", "1e2"}, {"--jitter", "--seed", "18446744073709551616"}, {"--jitter", "--seed"}} {
			marker := filepath.Join(t.TempDir(), fmt.Sprintf("spawn-%d", i))
			args := append([]string{"--json"}, flags...)
			args = append(args, "--", h, "-touch", marker, "-exit", "0")
			out, _ := run(t, 2, args...)
			e := decodeEnvelope(t, out)
			if e.Result != nil || e.Error == nil || e.Error.Code != "usage_error" {
				t.Fatalf("env=%+v", e)
			}
			if _, err := os.Stat(marker); !os.IsNotExist(err) {
				t.Fatalf("非法seed启动了夹具：%v", err)
			}
		}
	})
	t.Run("种子模式与计划同源", func(t *testing.T) {
		for _, seed := range []uint64{0, 1, ^uint64(0)} {
			base := []string{"--jitter", "--seed", strconv.FormatUint(seed, 10), "-n", "4", "-d", "10ms", "-b", "exponential", "--max-delay", "30ms"}
			tail := []string{"--", h, "-exit", "1"}
			args := append(append([]string{"--json"}, base...), tail...)
			out, _ := run(t, 1, args...)
			want := delayBefores(t, string(out))
			random := core.NewJitterSource(seed)
			for n := 1; n < 4; n++ {
				bd := core.ComputeDelay(n, core.DelayConfig{Base: 10 * time.Millisecond, Strategy: core.BackoffExponential, Factor: 2, MaxDelay: 30 * time.Millisecond, Jitter: true, RandFloat: random})
				if want[n] != core.DurationMs(bd.Actual) {
					t.Fatalf("计划不等：%v", want)
				}
			}
			for _, mode := range [][]string{nil, {"-v"}, {"-vv"}, {"-q"}, {"-q", "-vv"}, {"--json", "-vv"}} {
				a := append(append(append([]string{}, mode...), base...), tail...)
				o, e := run(t, 1, a...)
				if len(mode) > 0 && mode[0] == "--json" {
					if !sameFloats(delayBefores(t, string(o)), want) {
						t.Fatal("json改变计划")
					}
					continue
				}
				if len(mode) > 0 && mode[0] == "-q" {
					if len(e) != 0 {
						t.Fatalf("quiet stderr=%s", e)
					}
					continue
				}
				matches := regexp.MustCompile(`retrying in ([^ ]+)\.\.\.`).FindAllSubmatch(e, -1)
				if len(matches) != 3 {
					t.Fatalf("预告=%s", e)
				}
				for i, m := range matches {
					d, err := time.ParseDuration(string(m[1]))
					if err != nil || core.DurationMs(d) != want[i+1] {
						t.Fatalf("预告和history不同：%s / %v", e, want)
					}
				}
				if len(mode) > 0 {
					v := regexp.MustCompile(` actual=([^\s]+)`).FindAllSubmatch(e, -1)
					if len(v) != 3 {
						t.Fatalf("verbose=%s", e)
					}
					for i, m := range v {
						d, err := time.ParseDuration(string(m[1]))
						if err != nil || core.DurationMs(d) != want[i+1] {
							t.Fatal("verbose改变计划")
						}
					}
				}
			}
		}
	})
	t.Run("双超时", func(t *testing.T) {
		out, _ := run(t, 124, "--json", "-n", "2", "-d", "1ms", "--timeout", "80ms", "--", h, "-hang")
		e := decodeEnvelope(t, out)
		if e.Result.AttemptsUsed != 2 || !e.Result.History[0].TimedOut || !e.Result.History[1].TimedOut || e.Error.Code != "retries_exhausted" {
			t.Fatalf("单次=%+v", e)
		}
		for _, child := range [][]string{{"-hang"}, {"-exit", "1"}} {
			a := []string{"--json", "-n", "3", "-d", "2s", "--timeout-total", "150ms", "--", h}
			a = append(a, child...)
			out, _ := run(t, 124, a...)
			e := decodeEnvelope(t, out)
			if e.Error == nil || e.Error.Code != "timeout" || e.Result.AttemptsUsed != 1 {
				t.Fatalf("总超时=%+v", e)
			}
		}
	})
	t.Run("环境cwd及Unicode路径", func(t *testing.T) {
		cwd := filepath.Join(t.TempDir(), "中文 空格")
		if err := os.Mkdir(cwd, 0700); err != nil {
			t.Fatal(err)
		}
		cmd := exec.Command(bin, "--json", "-n", "2", "-d", "1ms", "--", h, "-echo-context", "-exit", "1")
		cmd.Dir = cwd
		cmd.Env = append(os.Environ(), "RETRYX_ATTEMPT=99", "RETRYX_MAX_ATTEMPTS=88", "RETRYX_TEST_SYNTHETIC=合成值")
		var out, errb bytes.Buffer
		cmd.Stdout = &out
		cmd.Stderr = &errb
		code := exitCode(cmd.Run())
		if code != 1 {
			t.Fatalf("exit=%d", code)
		}
		e := decodeEnvelope(t, out.Bytes())
		if e.Result.AttemptsUsed != 2 {
			t.Fatal(e)
		}
		lines := strings.Split(strings.TrimSpace(errb.String()), "\n")
		if len(lines) != 2 {
			t.Fatalf("stderr=%s", errb.String())
		}
		for i, line := range lines {
			var c map[string]string
			if err := json.Unmarshal([]byte(line), &c); err != nil {
				t.Fatal(err)
			}
			if c["cwd"] != cwd || c["attempt"] != strconv.Itoa(i+1) || c["max"] != "2" || c["synthetic"] != "合成值" {
				t.Fatalf("context=%v", c)
			}
		}
	})
	t.Run("双轨透传与单envelope", func(t *testing.T) {
		for _, mode := range [][]string{nil, {"--json"}, {"-q"}, {"-q", "-vv"}, {"--no-color"}} {
			a := append(append([]string{}, mode...), "-n", "1", "--", h, "-exit", "0", "-stdout", "中文stdout\r\n", "-stderr", "中文stderr", "-crlf")
			out, errb := run(t, 0, a...)
			if len(mode) > 0 && mode[0] == "--json" {
				e := decodeEnvelope(t, out)
				if !e.OK || e.Result.AttemptsUsed != 1 || !bytes.Contains(errb, []byte("中文stdout\r\n")) {
					t.Fatalf("json=%s stderr=%s", out, errb)
				}
			} else if string(out) != "中文stdout\r\n" {
				t.Fatalf("stdout=%q", out)
			}
			if !bytes.Contains(errb, []byte("中文stderr\r\n")) || bytes.Contains(errb, []byte("\x1b[")) {
				t.Fatalf("stderr=%q", errb)
			}
		}
	})
	t.Run("五条帮助例完整参数的私有等价helper", func(t *testing.T) {
		// 保留全部retryx参数与默认值；替换外部curl/npm/脚本/false，不访问公网业务服务。
		_, errb := run(t, 0, "--", h, "-exit", "1", "-succeed-on", "2")
		if !bytes.Contains(errb, []byte("retrying in 1s")) {
			t.Fatalf("默认延迟=%s", errb)
		}
		_, errb = run(t, 0, "--max-attempts", "5", "--delay", "2s", "--backoff", "exponential", "--jitter", "--timeout", "30s", "--", h, "-exit", "1", "-succeed-on", "2")
		if !bytes.Contains(errb, []byte("attempt 2/5 succeeded")) {
			t.Fatalf("示例2=%s", errb)
		}
		_, errb = run(t, 0, "--retry-on-exit", "1,126", "--timeout-total", "60s", "--", h, "-exit", "1", "-succeed-on", "2")
		if !bytes.Contains(errb, []byte("attempt 2/3 succeeded")) {
			t.Fatalf("示例3=%s", errb)
		}
		out, _ := run(t, 1, "--json", "--max-attempts", "2", "--delay", "500ms", "--", h, "-exit", "1")
		if got := delayBefores(t, string(out)); !sameFloats(got, []float64{0, 500}) {
			t.Fatalf("示例4=%v", got)
		}
		args := []string{"--jitter", "--seed", "1", "--max-attempts", "3", "--delay", "200ms", "--", h, "-exit", "1"}
		_, first := run(t, 1, args...)
		_, second := run(t, 1, args...)
		re := regexp.MustCompile(`retrying in ([^ ]+)\.\.\.`)
		if fmt.Sprint(re.FindAllString(string(first), -1)) != fmt.Sprint(re.FindAllString(string(second), -1)) {
			t.Fatalf("示例5计划不同：%s / %s", first, second)
		}
	})
}
