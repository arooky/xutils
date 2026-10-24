package cli

import (
	"encoding/json"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/output"
)

func TestSeed_RejectsBeforeStart(t *testing.T) {
	h := buildHelper(t)
	started := []string{h, "-echo-args", "STARTED"}
	cases := [][]string{
		{"--jitter", "--seed"},
		{"--jitter", "--seed="},
		append([]string{"--jitter", "--seed", "1", "--seed", "2", "--"}, started...),
		append([]string{"--jitter", "--seed", "0", "--seed", "0", "--"}, started...),
		append([]string{"--jitter", "--seed", "abc", "--"}, started...),
		append([]string{"--jitter", "--seed", "-1", "--"}, started...),
		append([]string{"--jitter", "--seed=-1", "--"}, started...),
		append([]string{"--jitter", "--seed", "1.5", "--"}, started...),
		append([]string{"--jitter", "--seed", "0x10", "--"}, started...),
		append([]string{"--jitter", "--seed", "1e2", "--"}, started...),
		append([]string{"--jitter", "--seed", "+1", "--"}, started...),
		append([]string{"--jitter", "--seed", " 1", "--"}, started...),
		append([]string{"--jitter", "--seed", "18446744073709551616", "--"}, started...),
		append([]string{"--seed", "1", "--"}, started...),
		append([]string{"--jitter=false", "--seed", "1", "--"}, started...),
		append([]string{"--json", "--seed", "nope", "--"}, started...),
	}
	for _, args := range cases {
		t.Run(strings.Join(args, " "), func(t *testing.T) {
			out, errb, exit := runCLI(args)
			if exit != 2 {
				t.Fatalf("exit=%d stderr=%s stdout=%s", exit, errb, out)
			}
			if strings.Contains(out, "STARTED") || strings.Contains(errb, "STARTED") {
				t.Fatalf("非法 seed 启动了夹具\nstdout=%s\nstderr=%s", out, errb)
			}
			if strings.Contains(strings.Join(args, " "), "--json") {
				var env output.Envelope
				if err := json.Unmarshal([]byte(out), &env); err != nil {
					t.Fatal(err)
				}
				if env.OK || env.Error == nil || env.Error.Code != "usage_error" || env.Result != nil {
					t.Fatalf("JSON 用法错误：%+v", env)
				}
			}
		})
	}
}

func TestSeed_ZeroAndMaxRepeat(t *testing.T) {
	h := buildHelper(t)
	for _, seed := range []string{"0", "18446744073709551615", "01"} {
		t.Run(seed, func(t *testing.T) {
			args := []string{"--json", "--jitter", "--seed", seed, "--max-attempts", "3", "--delay", "1ms", "--", h, "-exit", "1"}
			first, _, exit1 := runCLI(args)
			second, _, exit2 := runCLI(args)
			if exit1 != 1 || exit2 != 1 {
				t.Fatalf("exit %d / %d", exit1, exit2)
			}
			d1 := delayBefores(t, first)
			d2 := delayBefores(t, second)
			if !sameFloats(d1, d2) || len(d1) != 3 || d1[0] != 0 {
				t.Fatalf("计划延迟=%v vs %v", d1, d2)
			}
			assertNoSeedField(t, first)
		})
	}
	one := delayBefores(t, mustRun(t, []string{"--json", "--jitter", "--seed", "1", "--max-attempts", "3", "--delay", "1ms", "--", h, "-exit", "1"}))
	padded := delayBefores(t, mustRun(t, []string{"--json", "--jitter", "--seed", "01", "--max-attempts", "3", "--delay", "1ms", "--", h, "-exit", "1"}))
	if !sameFloats(one, padded) {
		t.Fatalf("十进制前导零应等于种子 1：%v vs %v", padded, one)
	}
}

func TestSeed_ModesDoNotChangeSequence(t *testing.T) {
	h := buildHelper(t)
	body := []string{"--jitter", "--seed", "42", "--max-attempts", "4", "--delay", "1ms", "--backoff", "linear", "--max-delay", "5ms", "--", h, "-exit", "1"}
	jsonOut := mustRun(t, append([]string{"--json"}, body...))
	quietJSON := mustRun(t, append([]string{"-q", "--json"}, body...))
	want := delayBefores(t, jsonOut)
	if !sameFloats(want, delayBefores(t, quietJSON)) {
		t.Fatal("quiet 改变了计划延迟")
	}
	_, verboseErr, verboseExit := runCLI(append([]string{"-v"}, body...))
	if verboseExit != 1 {
		t.Fatalf("-v exit=%d", verboseExit)
	}
	_, veryErr, veryExit := runCLI(append([]string{"-vv"}, body...))
	if veryExit != 1 {
		t.Fatalf("-vv exit=%d", veryExit)
	}
	_, humanErr, humanExit := runCLI(body)
	if humanExit != 1 {
		t.Fatalf("人类轨 exit=%d", humanExit)
	}
	_, quietErr, quietExit := runCLI(append([]string{"-q"}, body...))
	if quietExit != 1 {
		t.Fatalf("-q exit=%d", quietExit)
	}
	if strings.Contains(quietErr, "retrying in") || strings.Contains(quietErr, "backoff ") {
		t.Fatalf("quiet 仍打印了进度：%s", quietErr)
	}
	if !sameFloats(want[1:], durationsToMs(t, humanErr, `retrying in (\S+)\.\.\.`)) {
		t.Fatalf("预告与 JSON 计划延迟不一致\nstderr=%s\nwant=%v", humanErr, want)
	}
	if !sameFloats(want[1:], durationsToMs(t, verboseErr, `actual=(\S+)`)) {
		t.Fatalf("verbose 与 JSON 不一致\nstderr=%s", verboseErr)
	}
	if !sameFloats(want[1:], durationsToMs(t, veryErr, `actual=(\S+)`)) {
		t.Fatalf("-vv 与 JSON 不一致\nstderr=%s", veryErr)
	}
}

func mustRun(t *testing.T, args []string) string {
	t.Helper()
	out, errb, exit := runCLI(args)
	if exit != 1 {
		t.Fatalf("args=%v exit=%d stderr=%s stdout=%s", args, exit, errb, out)
	}
	return out
}

func assertNoSeedField(t *testing.T, out string) {
	t.Helper()
	var raw map[string]json.RawMessage
	if err := json.Unmarshal([]byte(out), &raw); err != nil {
		t.Fatal(err)
	}
	if _, ok := raw["seed"]; ok {
		t.Fatal("envelope 不应新增 seed")
	}
	var result map[string]json.RawMessage
	if err := json.Unmarshal(raw["result"], &result); err != nil {
		t.Fatal(err)
	}
	if _, ok := result["seed"]; ok {
		t.Fatal("result 不应新增 seed")
	}
	for _, key := range []string{"attempts_used", "attempts_max", "final_exit_code", "total_duration_ms", "backoff", "history"} {
		if _, ok := result[key]; !ok {
			t.Fatalf("result 缺少 %s", key)
		}
	}
}

func durationsToMs(t *testing.T, text, pattern string) []float64 {
	t.Helper()
	re := regexp.MustCompile(pattern)
	matches := re.FindAllStringSubmatch(text, -1)
	if len(matches) == 0 {
		t.Fatalf("未匹配 %s：%s", pattern, text)
	}
	out := make([]float64, 0, len(matches))
	for _, m := range matches {
		d, err := time.ParseDuration(m[1])
		if err != nil {
			t.Fatalf("解析 %q：%v", m[1], err)
		}
		out = append(out, float64(d)/float64(time.Millisecond))
	}
	return out
}
