package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

func TestOSBrokenPipeOwnOutputBranches(t *testing.T) {
	bin := buildWaitx(t)
	bad := filepath.Join(t.TempDir(), "bad.exe")
	if err := os.WriteFile(bad, []byte{0, 1, 2, 3}, 0755); err != nil {
		t.Fatal(err)
	}
	// 用已定位但格式无效的可执行文件真正进入Start失败，不把目录LookPath失败冒作126。
	baseline, err := exec.Command(bin, "--json", "--once", "file", ".", "--", bad).Output()
	var env output.Envelope
	if exit, ok := err.(*exec.ExitError); !ok || exit.ExitCode() != 126 {
		t.Fatalf("启动失败夹具没有进入126：err=%v out=%s", err, baseline)
	}
	if err := json.Unmarshal(baseline, &env); err != nil || env.Result == nil || env.Result.Exec == nil || env.Result.Exec.ExitCode != 126 {
		t.Fatalf("启动失败报告：err=%v out=%s", err, baseline)
	}
	for _, tc := range []struct {
		name string
		args []string
	}{
		{"JSON成功", []string{"--json", "--once", "file", "."}},
		{"JSON未就绪", []string{"--json", "--once", "file", filepath.Join(t.TempDir(), "missing")}},
		{"JSON用法错误", []string{"--json"}},
		{"JSON输入错误", []string{"--json", "--timeout", "bad", "file", "."}},
		{"JSON解析错误", []string{"--json", "--unknown"}},
		{"JSON命令未找到", []string{"--json", "--once", "file", ".", "--", "waitx-deliberately-missing-command-29d8"}},
		{"JSON命令启动失败", []string{"--json", "--once", "file", ".", "--", bad}},
		{"人读", []string{"--once", "file", "."}},
		{"quiet", []string{"--quiet", "--once", "file", "."}},
		{"版本", []string{"--version"}},
		{"根帮助", []string{"--help"}},
		{"类型帮助", []string{"http", "http://127.0.0.1:1", "--help"}},
		{"补全", []string{"--completion", "bash"}},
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
			exit, ok := err.(*exec.ExitError)
			if runtime.GOOS != "windows" {
				if !ok || exit.ExitCode() != -1 || !strings.Contains(cmd.ProcessState.String(), "broken pipe") || ctx.Err() != nil {
					t.Fatalf("未保留Unix SIGPIPE：err=%v stderr=%s context=%v", err, errb.String(), ctx.Err())
				}
				t.Logf("Unix保持SIGPIPE：%s", cmd.ProcessState.String())
				return
			}
			if !ok || exit.ExitCode() != 1 || ctx.Err() != nil || !(strings.Contains(errb.String(), "输出错误") || strings.Contains(errb.String(), "无法写入补全脚本")) {
				t.Fatalf("Windows断管伪成功/无诊断：err=%v stderr=%s", err, errb.String())
			}
			t.Logf("Windows自身stdout断管exit=1，stderr=%s", errb.String())
		})
	}
}

type brokenResultWriter struct{}

func (brokenResultWriter) Write([]byte) (int, error) { return 0, io.ErrClosedPipe }

func TestOwnOutputWriterErrorsReturnFailure(t *testing.T) {
	for _, args := range [][]string{{"--once", "file", "."}, {"--json", "--once", "file", "."}, {"--help"}, {"--version"}, {"--completion", "bash"}} {
		var errb bytes.Buffer
		if code := Run(args, brokenResultWriter{}, &errb, false); code != 1 || errb.Len() == 0 {
			t.Fatalf("写错误未失败：args=%q code=%d stderr=%s", args, code, errb.String())
		}
	}
}
