//go:build unix

package cli

import (
	"testing"
	"time"
)

func TestJSONPublishingDoesNotChangeChildSIGPIPEHandling(t *testing.T) {
	bin := buildRetryx(t)
	// 若父在执行子程序之前忽略SIGPIPE，shell无法重新捕获继承的忽略信号，会错误返回0。
	out, _, code := runRetryxBounded(t, 5*time.Second, bin, "--json", "-n", "1", "--", "sh", "-c", `trap 'exit 7' PIPE; kill -PIPE $$`)
	env := decodeEnvelope(t, out)
	if code != 7 || env.Result == nil || env.Result.FinalExitCode != 7 || env.Result.AttemptsUsed != 1 {
		t.Fatalf("发布错误处理影响子程序信号：code=%d result=%+v", code, env)
	}
}
