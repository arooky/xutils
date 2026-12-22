package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func TestDurationRejectsBeforeStart(t *testing.T) {
	helper := buildTaskHelper(t)
	for _, flag := range []string{"--delay", "-d", "--max-delay", "-m", "--timeout", "-t", "--timeout-total"} {
		t.Run(flag, func(t *testing.T) {
			marker := filepath.Join(t.TempDir(), "不应 启动")
			for _, tc := range []struct {
				args []string
				json bool
				want int
			}{
				{[]string{flag + "="}, false, 3},
				{[]string{flag, "", "--json"}, true, 3},
				{[]string{"--json", flag + "= \t"}, true, 3},
				{[]string{flag, "1x"}, false, 3},
				{[]string{flag + "=--"}, false, 3},
				{[]string{flag, "-1s"}, false, 3},
				{[]string{"--json", flag, "", flag, "0"}, true, 3},
				{[]string{"--json", flag}, true, 2},
			} {
				args := append(tc.args, "--", helper, "touch", marker)
				out, diagnostic, code := runCLI(args)
				if _, err := os.Stat(marker); !os.IsNotExist(err) {
					t.Fatalf("参数 %q 未阻止启动，标记检查错误 %v，退出 %d", tc.args, err, code)
				}
				if code != tc.want || diagnostic == "" || (!tc.json && out != "") {
					t.Fatalf("参数 %q 退出 %d，stdout=%q stderr=%q", tc.args, code, out, diagnostic)
				}
				if tc.json {
					want := "invalid_input"
					if tc.want == 2 {
						want = "usage_error"
					}
					env := decodeEnvelope(t, []byte(out))
					if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != want {
						t.Fatalf("参数 %q 错误报告 %+v", tc.args, env)
					}
					if tc.want == 3 && !strings.Contains(diagnostic, env.Error.Message) {
						t.Fatalf("诊断与报告不一致 %q %q", diagnostic, env.Error.Message)
					}
				}
			}
		})
	}
}

func TestDurationMissingValue(t *testing.T) {
	for _, args := range [][]string{{"--timeout-total"}, {"-t"}, {"-vd", "--", "hostname", "--help"}} {
		out, diagnostic, code := runCLI(args)
		if code != 2 || out != "" || !strings.Contains(diagnostic, "需要一个值") {
			t.Fatalf("参数 %q 退出 %d，stdout=%q stderr=%q", args, code, out, diagnostic)
		}
	}
}

func TestDurationZeroAndChildArguments(t *testing.T) {
	helper := buildTaskHelper(t)
	child := []string{"--timeout=", "--timeout-total", "", "-d", "-m=", "--json", "--help"}
	args := []string{"-q", "-d0", "-m", "0", "-t1m30s", "--timeout=0", "--timeout-total", "0s", "--retry-on-stderr=", "--", helper, "echo"}
	out, diagnostic, code := runCLI(append(args, child...))
	var got []string
	if code != 0 || diagnostic != "" || json.Unmarshal([]byte(out), &got) != nil || !slices.Equal(got, child) {
		t.Fatalf("零值或子命令参数被误判，退出 %d stdout=%q stderr=%q", code, out, diagnostic)
	}
}
