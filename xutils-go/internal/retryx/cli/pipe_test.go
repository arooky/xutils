package cli

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/core"
	"github.com/xutils/xutils-go/internal/retryx/output"
)

func TestJSONOSBrokenPipeReturnsFailure(t *testing.T) {
	bin := buildRetryx(t)
	for _, tc := range []struct {
		name string
		args []string
		json bool
	}{
		{"JSON成功", []string{"--json", "-n", "1", "--", "hostname"}, true},
		{"JSON用法错误", []string{"--json", "--max-attempts", "0", "--", "hostname"}, true},
		{"JSON输入错误", []string{"--json", "--delay", "bad", "--", "hostname"}, true},
		{"JSON解析错误", []string{"--json", "--unknown"}, true},
		{"JSON找不到命令", []string{"--json", "--", "retryx-command-deliberately-missing-8c2d"}, true},
		{"JSON启动失败", []string{"--json", "-n", "1", "--", t.TempDir()}, true},
		{"版本", []string{"--version"}, false},
		{"帮助", []string{"--help"}, false},
		{"补全", []string{"--completion", "bash"}, false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			reader, writer, err := os.Pipe()
			if err != nil {
				t.Fatal(err)
			}
			_ = reader.Close()
			defer writer.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, tc.args...)
			var errb bytes.Buffer
			cmd.Stdout = writer
			cmd.Stderr = &errb
			err = cmd.Run()
			ee, ok := err.(*exec.ExitError)
			if runtime.GOOS != "windows" && !tc.json {
				if !ok || ee.ExitCode() != -1 || !strings.Contains(cmd.ProcessState.String(), "broken pipe") || ctx.Err() != nil {
					t.Fatalf("元信息输出未保持Unix SIGPIPE：err=%v stderr=%s", err, errb.String())
				}
				t.Logf("Unix元信息输出保持SIGPIPE：%s", cmd.ProcessState.String())
				return
			}
			if !ok || ee.ExitCode() != 1 || ctx.Err() != nil || !(strings.Contains(errb.String(), "输出错误") || strings.Contains(errb.String(), "无法写入补全脚本")) {
				t.Fatalf("真实stdout断管未报失败：err=%v stderr=%s context=%v", err, errb.String(), ctx.Err())
			}
			t.Logf("真实OS stdout断管：exit=1，stderr仅诊断：%s", errb.String())
		})
	}
}

func TestJSONSpoolPipeCleanupHelper(t *testing.T) {
	root := os.Getenv("RETRYX_JSON_PIPE_CLEANUP_ROOT")
	if root == "" {
		return
	}
	report := core.NewRetryReport(2000, "constant", 16, root)
	for i := 1; i <= 2000; i++ {
		if err := report.AppendAttempt(core.AttemptRecord{Attempt: i, ExitCode: 1}); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(9)
		}
	}
	err := output.WriteJSON(os.Stdout, report, false, nil)
	cleanup := report.Close()
	if err == nil || cleanup != nil {
		fmt.Fprintf(os.Stderr, "未观察断管或清理失败：%v %v\n", err, cleanup)
		os.Exit(9)
	}
	fmt.Fprintln(os.Stderr, "真实断管已完成历史和结果暂存清理")
	os.Exit(1)
}

func TestJSONOSBrokenPipeCleansPrivateFiles(t *testing.T) {
	root := t.TempDir()
	reader, writer, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	_ = reader.Close()
	defer writer.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestJSONSpoolPipeCleanupHelper$")
	cmd.Env = append(os.Environ(), "RETRYX_JSON_PIPE_CLEANUP_ROOT="+root)
	var errb bytes.Buffer
	cmd.Stdout = writer
	cmd.Stderr = &errb
	err = cmd.Run()
	ee, ok := err.(*exec.ExitError)
	entries, readErr := os.ReadDir(root)
	if !ok || ee.ExitCode() != 1 || ctx.Err() != nil || readErr != nil || len(entries) != 0 || !strings.Contains(errb.String(), "已完成历史和结果暂存清理") {
		t.Fatalf("断管未清理：err=%v stdout_folders=%v read=%v stderr=%s", err, entries, readErr, errb.String())
	}
}
