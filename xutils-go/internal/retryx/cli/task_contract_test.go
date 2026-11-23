package cli

import (
	"bytes"
	"encoding/json"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"
)

func TestCurrentHelpExamplesAndTwoRetryTasks(t *testing.T) {
	bin := buildRetryx(t)
	for _, args := range [][]string{{"--", "hostname"}, {"--json", "--max-attempts", "2", "--delay", "500ms", "--", "hostname"}, {"--retry-on-exit", "1", "--timeout-total", "10s", "--", "hostname"}, append([]string{"--jitter", "--seed", "1", "--max-attempts", "3", "--delay", "200ms", "--"}, failureExampleArgv()...)} {
		want := 0
		if strings.Contains(strings.Join(args, " "), "--seed") {
			want = 1
		}
		_, _, code := runRetryxBounded(t, 5*time.Second, bin, args...)
		if code != want {
			t.Fatalf("帮助例：args=%q exit=%d want=%d", args, code, want)
		}
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, err := exec.Command(bin, "--completion", shell).Output()
		if err != nil || len(out) == 0 {
			t.Fatalf("补全输出例：%s %v", shell, err)
		}
		if err := os.WriteFile(filepath.Join(t.TempDir(), "retryx."+shell), out, 0600); err != nil {
			t.Fatal(err)
		}
	}
	helper := buildHelper(t)
	for _, tc := range []struct {
		name           string
		flags          []string
		attempts, code int
	}{
		{"临时失败第二次成功", nil, 2, 0},
		{"白名单未命中立即停止", []string{"--retry-on-exit", "2"}, 1, 1},
	} {
		t.Run(tc.name, func(t *testing.T) {
			args := append([]string{"--json", "-n", "3", "-d", "10ms"}, tc.flags...)
			args = append(args, "--", helper, "-exit", "1", "-succeed-on", "2")
			out, _, code := runRetryxBounded(t, 5*time.Second, bin, args...)
			env := decodeEnvelope(t, out)
			if code != tc.code || env.Result == nil || env.Result.AttemptsUsed != tc.attempts {
				t.Fatalf("任务不符合：code=%d env=%+v", code, env)
			}
		})
	}
}

func TestCompletionStandaloneAndBadFactorDoNotSpawn(t *testing.T) {
	bin, helper := buildRetryx(t), buildTaskHelper(t)
	for _, args := range [][]string{{"--completion", "fish"}, {"--completion", "bash", "--json"}, {"--completion", "bash", "--help"}, {"--completion", "bash", "--", "never-run"}, {"--completion", "bash", "--completion", "zsh"}} {
		out, errb, code := runRetryxBounded(t, 5*time.Second, bin, args...)
		if code != 2 || len(out) != 0 || len(errb) == 0 {
			t.Fatalf("管理冲突：args=%q code=%d out=%s err=%s", args, code, out, errb)
		}
	}
	for _, factor := range []string{"NaN", "+Inf", "-Inf"} {
		marker := filepath.Join(t.TempDir(), "never-run")
		out, _, code := runRetryxBounded(t, 5*time.Second, bin, "--json", "--backoff-factor", factor, "--", helper, "touch", marker)
		if code != 2 || decodeEnvelope(t, out).Result != nil {
			t.Fatalf("非有限因子进入执行：%s %d %s", factor, code, out)
		}
		if _, err := os.Stat(marker); !os.IsNotExist(err) {
			t.Fatal("非法因子启动目标")
		}
	}
}

type brokenJSONOutput struct{}

func (brokenJSONOutput) Write([]byte) (int, error) { return 0, io.ErrClosedPipe }
func TestJSONWriteFailureDoesNotReturnSuccess(t *testing.T) {
	helper := buildHelper(t)
	var errb bytes.Buffer
	if code := Run([]string{"--json", "--", helper, "-exit", "0"}, brokenJSONOutput{}, &errb, false); code != 1 || !strings.Contains(errb.String(), "输出错误") {
		t.Fatalf("断管伪成功：code=%d stderr=%s", code, errb.String())
	}
}

func TestRetryxNormalBackgroundArgumentsAndStdin(t *testing.T) {
	bin, helper := buildRetryx(t), buildTaskHelper(t)
	pidfile := filepath.Join(t.TempDir(), "pids.json")
	if out, err := exec.Command(bin, "-n", "1", "--", helper, "background", pidfile).CombinedOutput(); err != nil {
		t.Fatalf("正常命令：%v %s", err, out)
	}
	raw, err := os.ReadFile(pidfile)
	if err != nil {
		t.Fatal(err)
	}
	var pids []int
	if json.Unmarshal(raw, &pids) != nil || len(pids) != 2 {
		t.Fatal("自建后台未发布PID")
	}
	defer func() {
		if process, err := os.FindProcess(pids[1]); err == nil {
			_ = process.Kill()
			_ = process.Release()
		}
	}()
	if runtime.GOOS == "windows" {
		deadline := time.Now().Add(time.Second)
		for procAlive(pids[1]) {
			if time.Now().After(deadline) {
				t.Fatal("Windows既有正常Job关闭没有清理后台")
			}
			time.Sleep(5 * time.Millisecond)
		}
	} else if !procAlive(pids[1]) {
		t.Fatal("Unix正常结束不应额外杀后台")
	}
	args := []string{"--help", "--completion", "pwsh", "a b", "中文", "$(touch never)", ";|&"}
	argv := append([]string{"--", helper, "echo"}, args...)
	out, err := exec.Command(bin, argv...).Output()
	if err != nil {
		t.Fatal(err)
	}
	var got []string
	if json.Unmarshal(out, &got) != nil || strings.Join(got, "|") != strings.Join(args, "|") {
		t.Fatalf("命令argv被重解释：%q", out)
	}
	cmd := exec.Command(bin, "--", helper, "stdin")
	cmd.Stdin = strings.NewReader("中文\x00stdin")
	out, err = cmd.Output()
	if err != nil || string(out) != "中文\x00stdin" {
		t.Fatalf("stdin不原样：%v %q", err, out)
	}
	out, _, code := runRetryxBounded(t, 5*time.Second, bin, "--max-attempts", strconv.Itoa(int(^uint(0)>>1)), "--", helper, "exit", "0")
	if code != 0 {
		t.Fatalf("巨大参数仍预分配失败：%d %s", code, out)
	}
}
