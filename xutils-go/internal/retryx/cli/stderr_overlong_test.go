package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"os/exec"
	"strconv"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/output"
)

// overlongStderrBytes 超过 1 MiB 单行匹配上限。io.Pipe 没有缓冲，
// 旧 Scanner 停读后子进程再写就会堵住 cmd.Wait。2 MiB 足以落到那条路径上。
const overlongStderrBytes = 2 << 20

// stderrOverlongDeadline 是回归自己的截止时间。旧实现应在这里失败，而不是拖住测试进程。
const stderrOverlongDeadline = 20 * time.Second

func TestExec_StderrOverlongNoNewline(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)
	stdout, stderr, exit := runRetryxBounded(t, stderrOverlongDeadline, bin,
		"--json", "-n", "2", "--delay", "1ms", "--retry-on-stderr", "x",
		"--", h, "-exit", "0", "-stderr-bytes", strconv.Itoa(overlongStderrBytes),
	)
	if exit != 0 {
		t.Fatalf("超长无换行不应重试，exit=%d stdout=%s", exit, stdout)
	}
	env := decodeEnvelope(t, stdout)
	if !env.OK || env.Result == nil || env.Result.AttemptsUsed != 1 {
		t.Fatalf("不应因超长行重试：ok=%v result=%+v", env.OK, env.Result)
	}
	if len(stderr) != overlongStderrBytes || !allFill(stderr, 'x') {
		t.Fatalf("stderr 未完整透传：len=%d", len(stderr))
	}
}

func TestExec_StderrOverlongThenMatch(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)
	for _, crlf := range []bool{false, true} {
		name := "lf"
		if crlf {
			name = "crlf"
		}
		t.Run(name, func(t *testing.T) {
			args := []string{
				"--json", "-n", "2", "--delay", "1ms", "--retry-on-stderr", "limited",
				"--", h, "-exit", "0", "-succeed-on", "2",
				"-stderr-bytes", strconv.Itoa(overlongStderrBytes),
				"-stderr-newline", "-stderr", "rate limited",
			}
			if crlf {
				args = append(args, "-crlf")
			}
			stdout, stderr, exit := runRetryxBounded(t, stderrOverlongDeadline, bin, args...)
			if exit != 0 {
				t.Fatalf("超长行后的匹配行应重试并在第二次成功，exit=%d stdout=%s", exit, stdout)
			}
			env := decodeEnvelope(t, stdout)
			if !env.OK || env.Result == nil || env.Result.AttemptsUsed != 2 {
				t.Fatalf("后续正常行应触发重试：ok=%v result=%+v", env.OK, env.Result)
			}
			nl := []byte{'\n'}
			if crlf {
				nl = []byte{'\r', '\n'}
			}
			want := append(bytes.Repeat([]byte{'x'}, overlongStderrBytes), nl...)
			want = append(want, []byte("rate limited")...)
			want = append(want, nl...)
			if !bytes.Equal(stderr, want) {
				t.Fatalf("透传长度=%d，期望 %d", len(stderr), len(want))
			}
		})
	}
}

// runRetryxBounded 只等待本次启动的 retryx。截止到达时由 CommandContext 结束该进程。
func runRetryxBounded(t *testing.T, deadline time.Duration, bin string, args ...string) (stdout, stderr []byte, exit int) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), deadline)
	defer cancel()
	cmd := exec.CommandContext(ctx, bin, args...)
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	err := cmd.Run()
	if ctx.Err() == context.DeadlineExceeded {
		t.Fatalf("%s 内未结束：超长 stderr 堵住了等待。旧 Scanner 停读会这样失败，而不是一直挂住测试进程", deadline)
	}
	if err != nil {
		var ee *exec.ExitError
		if !errors.As(err, &ee) {
			t.Fatalf("运行 retryx：%v", err)
		}
		exit = ee.ExitCode()
	}
	return out.Bytes(), errb.Bytes(), exit
}

func decodeEnvelope(t *testing.T, stdout []byte) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal(stdout, &env); err != nil {
		t.Fatalf("解析 JSON：%v\n%s", err, stdout)
	}
	return env
}

func allFill(b []byte, fill byte) bool {
	for _, c := range b {
		if c != fill {
			return false
		}
	}
	return true
}
