package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func TestTopLiteralContract(t *testing.T) {
	for _, value := range []string{"abc", "1.5", "", "9999999999999999999999999", "0", "-1", "10001", "08"} {
		for _, args := range [][]string{{"--json", "--top", value}, {"--top=" + value, "--json"}} {
			out, errb, code := runCLI(args...)
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatal(err)
			}
			if code != 3 || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != "invalid_top" || errb == "" {
				t.Errorf("参数=%q 预期3/invalid_top，实际exit=%d stdout=%s stderr=%s", args, code, out, errb)
			}
		}
	}
	out, _, code := runCLI("--json", "--top")
	if code != 2 || !strings.Contains(out, `"usage_error"`) {
		t.Fatalf("缺值应2/usage_error: %d %s", code, out)
	}
	root := t.TempDir()
	for _, value := range []string{"1", "8", "010", "0x10", "10000"} {
		out, errb, code := runCLI("--json", "--top", value, root)
		if code != 0 {
			t.Fatalf("合法top=%s: %d %s %s", value, code, out, errb)
		}
	}
}

func TestNULPathIsInvalidInput(t *testing.T) {
	out, errb, code := runCLI("--json", "bad\x00path")
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if code != core.ExitInvalidInput || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidInput || errb == "" {
		t.Fatalf("预期3/invalid_input，实际exit=%d stdout=%s stderr=%s", code, out, errb)
	}
}

func TestColorPrecedence(t *testing.T) {
	t.Setenv("NO_COLOR", "")
	if !colorFrom(false, true) || colorFrom(false, false) || colorFrom(true, true) {
		t.Fatal("TTY/flag颜色检测错误")
	}
	t.Setenv("NO_COLOR", "1")
	if colorFrom(false, true) || colorFrom(true, true) {
		t.Fatal("NO_COLOR必须禁止TTY颜色")
	}
}
