package cli

import (
	"bytes"
	"io"
	"os/exec"
	"strings"
	"testing"
)

func TestCompletionIsStandaloneAndHasNoExecutionSideEffects(t *testing.T) {
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, err, code := runCLI("--completion", shell)
		if code != 0 || err != "" || !strings.Contains(out, "--timeout") || !strings.Contains(out, "--completion") || !strings.Contains(out, "--non-empty") {
			t.Fatalf("shell=%s code=%d stderr=%s", shell, code, err)
		}
		if strings.Contains(out, "waitx --help") || strings.Contains(out, "exec.Command") {
			t.Fatal("补全不得执行目标取元数据")
		}
	}
	for _, args := range [][]string{
		{"--completion", "fish"}, {"--completion", ""}, {"--completion", "bash", "--json"},
		{"--completion", "bash", "file", "."}, {"--completion", "bash", "--once"},
		{"--completion", "bash", "--", "synthetic-command"}, {"--completion", "bash", "--help"},
		{"--completion", "bash", "--completion", "zsh"},
	} {
		out, err, code := runCLI(args...)
		if code != 2 || out != "" || err == "" {
			t.Fatalf("args=%q code=%d out=%s err=%s", args, code, out, err)
		}
	}
}

func TestTargetHelpRoutesWithTargetsAndGlobalFlags(t *testing.T) {
	bin := buildWaitx(t)
	for _, args := range [][]string{
		{"http", "http://127.0.0.1:1", "--help"},
		{"--json", "--help", "http", "http://127.0.0.1:1"},
		{"http", "--timeout", "1s", "http://127.0.0.1:1", "-h"},
		{"udp", "127.0.0.1", "1", "--help"},
		{"--once", "udp", "127.0.0.1", "1", "--help"},
		{"file", ".", "--json", "--help"},
	} {
		out, err := exec.Command(bin, args...).CombinedOutput()
		if err != nil {
			t.Fatalf("args=%q err=%v out=%s", args, err, out)
		}
		kind := "file"
		if strings.Contains(strings.Join(args, " "), "http") {
			kind = "http"
		} else if strings.Contains(strings.Join(args, " "), "udp") {
			kind = "udp"
		}
		if !strings.HasPrefix(string(out), "waitx "+kind+" —") || (kind == "http" && !strings.Contains(string(out), "--header")) {
			t.Fatalf("类型帮助路由失败：args=%q out=%s", args, out)
		}
	}
	helper := buildTaskHelper(t)
	out, err := exec.Command(bin, "--once", "file", ".", "--", helper, "echo", "--help").CombinedOutput()
	if err != nil || !strings.Contains(string(out), `["--help"]`) || strings.Contains(string(out), "用法：") {
		t.Fatalf("子进程--help被截获：err=%v out=%s", err, out)
	}
	out, err = exec.Command(bin, "--help", "--", "http", "--help").CombinedOutput()
	if err != nil || !strings.HasPrefix(string(out), "waitx —") {
		t.Fatalf("--之后的类型被误识别：err=%v out=%s", err, out)
	}
}

type completionBrokenWriter struct{}

func (completionBrokenWriter) Write([]byte) (int, error) { return 0, io.ErrClosedPipe }
func TestCompletionWriteFailureIsNotSuccessful(t *testing.T) {
	var stderr bytes.Buffer
	code := Run([]string{"--completion", "bash"}, completionBrokenWriter{}, &stderr, false)
	if code != 1 || !strings.Contains(stderr.String(), "无法写入") {
		t.Fatalf("code=%d stderr=%s", code, stderr.String())
	}
}

func TestTaskHelpShowsRelevantOptionsWithoutProtocolHistory(t *testing.T) {
	for _, kind := range []string{"file", "tcp", "http", "pid", "name", "unix", "udp"} {
		out, err, code := runCLI(kind, "--help")
		if code != 0 || err != "" || !strings.Contains(out, "waitx "+kind) || !strings.Contains(out, "--timeout") {
			t.Fatalf("kind=%s code=%d err=%s", kind, code, err)
		}
		for _, internal := range []string{"envelope", "机器轨", "v0.", "kind 是"} {
			if strings.Contains(out, internal) {
				t.Fatalf("面向用户帮助含内部描述：%s", internal)
			}
		}
		if kind != "http" && strings.Contains(out, "--header") {
			t.Fatalf("%s帮助不应列HTTP请求头", kind)
		}
		if strings.Contains(out, "--non-empty") != (kind == "file") {
			t.Fatalf("%s 帮助中的文件条件范围错误", kind)
		}
		switch kind {
		case "tcp", "http", "udp", "unix":
			if !strings.Contains(out, "不能据此确认服务已停止") {
				t.Fatalf("%s 缺少反向探测说明", kind)
			}
		}
	}
}
