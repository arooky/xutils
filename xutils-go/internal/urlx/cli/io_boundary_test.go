package cli

import (
	"errors"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

type partialFailureReader struct{ sent bool }

func (r *partialFailureReader) Read(p []byte) (int, error) {
	if !r.sent {
		r.sent = true
		return copy(p, "https://example.com/\n"), nil
	}
	return 0, errors.New("合成stdin读取失败")
}

func TestStdinReadFailureDiscardsBufferedRows(t *testing.T) {
	for _, args := range [][]string{{"--json", "-"}, {"--json", "-", "--set", "a=1"}} {
		out, errb, code := runCLIStdin(&partialFailureReader{}, args...)
		if code != core.ExitIO || !strings.Contains(errb, "合成stdin读取失败") {
			t.Fatalf("code=%d out=%s err=%s", code, out, errb)
		}
		e := decodeEnvelope(t, out)
		if e.OK || e.Result != nil || e.Command != core.CommandName || e.Error == nil || e.Error.Code != core.CodeIOError || strings.Contains(out, "example.com") {
			t.Fatalf("不得提前输出缓冲行：%s", out)
		}
	}
}

func TestColorPriority(t *testing.T) {
	for _, env := range []string{"", "1"} {
		t.Setenv("NO_COLOR", env)
		for _, flag := range []bool{false, true} {
			for _, tty := range []bool{false, true} {
				want := !flag && env == "" && tty
				if colorFrom(flag, tty) != want {
					t.Fatalf("NO_COLOR=%q flag=%v tty=%v", env, flag, tty)
				}
			}
		}
	}
}
