package output

import (
	"bytes"
	"context"
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/retryx/core"
)

func TestCancellationBeforeStartJSON(t *testing.T) {
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	signals := make(chan os.Signal, 1)
	signals <- os.Interrupt
	out := core.Retry(context.Background(), core.Options{
		MaxAttempts: 1, Argv: []string{exe, "-test.run=^$"}, Signals: signals, Backoff: core.BackoffConstant,
	})
	var buf bytes.Buffer
	if err := WriteJSON(&buf, out.Report, out.ExitCode == 0, out.Err); err != nil {
		t.Fatal(err)
	}
	var env Envelope
	if err := json.Unmarshal(buf.Bytes(), &env); err != nil || out.ExitCode != 130 || env.OK ||
		env.Error == nil || env.Error.Code != "interrupted" || !strings.Contains(env.Error.Message, "取消") ||
		env.Result == nil || env.Result.FinalExitCode != 130 || env.Result.AttemptsUsed != 0 ||
		env.Result.History == nil || len(env.Result.History) != 0 {
		t.Fatalf("启动前取消应保留空数组和错误说明：%v %s", err, buf.String())
	}
}

func TestWriteJSON_SuccessEnvelope(t *testing.T) {
	rep := &core.RetryReport{
		AttemptsUsed:    2,
		AttemptsMax:     3,
		FinalExitCode:   0,
		TotalDurationMs: 12.5,
		Backoff:         "constant",
		History: []core.AttemptRecord{{
			Attempt: 1, ExitCode: 1, DurationMs: 1, DelayBeforeMs: 0, TimedOut: false,
		}, {
			Attempt: 2, ExitCode: 0, DurationMs: 1, DelayBeforeMs: 10, TimedOut: false,
		}},
	}
	var buf bytes.Buffer
	if err := WriteJSON(&buf, rep, true, nil); err != nil {
		t.Fatal(err)
	}
	var env Envelope
	if err := json.Unmarshal(buf.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	if env.Tool != "retryx" || env.Version != core.Version || env.Command != "retryx" {
		t.Errorf("头部：%+v", env)
	}
	if !env.OK || env.Error != nil || env.Result == nil {
		t.Errorf("成功 envelope 异常：ok=%v err=%v result=%v", env.OK, env.Error, env.Result)
	}
	if env.Result.AttemptsUsed != 2 || env.Result.History[0].DelayBeforeMs != 0 {
		t.Errorf("result：%+v", env.Result)
	}
}

func TestWriteJSON_NullResult(t *testing.T) {
	var buf bytes.Buffer
	err := WriteJSON(&buf, nil, false, &core.Error{Code: core.CodeCommandNotFound, Message: "executable not found: x"})
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(buf.String(), `"result": null`) && !strings.Contains(buf.String(), `"result":null`) {
		t.Errorf("result 应为 null：%s", buf.String())
	}
	if !strings.Contains(buf.String(), "command_not_found") {
		t.Errorf("缺少 error.code：%s", buf.String())
	}
}

func TestColorize_NoColorPreservesText(t *testing.T) {
	s := FormatAttemptOK(1, 3)
	if Colorize(s, KindOK, false) != s {
		t.Fatal("无色时不得改写文本")
	}
	colored := Colorize(s, KindOK, true)
	if !strings.Contains(colored, s) || !strings.Contains(colored, "\033[32m") {
		t.Errorf("着色异常：%q", colored)
	}
}
