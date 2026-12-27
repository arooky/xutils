package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/waitx/output"
)

func TestFileConditionExecution(t *testing.T) {
	t.Setenv("WAITX_RUNTIME_HELPER", "1")
	dir := t.TempDir()
	empty, full, missing := filepath.Join(dir, "空 文件"), filepath.Join(dir, "非空文件"), filepath.Join(dir, "缺失")
	if err := os.WriteFile(empty, nil, 0600); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(full, []byte{0}, 0600); err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		path    string
		flags   string
		exit    int
		message string
	}{
		{empty, "--once", 0, "exists"},
		{empty, "--once --invert", 1, "exists"},
		{full, "--once", 0, "exists"},
		{full, "--once --invert", 1, "exists"},
		{missing, "--once", 1, "not found"},
		{missing, "--once --invert", 0, "not found"},
		{empty, "--once --non-empty", 1, "empty"},
		{empty, "--once --non-empty --invert", 0, "empty"},
		{full, "--once --non-empty", 0, "non-empty"},
		{full, "--once --non-empty --invert", 1, "non-empty"},
		{missing, "--once --non-empty", 1, "not found"},
		{missing, "--once --non-empty --invert", 0, "not found"},
		{dir, "--once --non-empty", 1, "not a regular file"},
		{dir, "--once --non-empty --invert", 1, "not a regular file"},
		{dir, "--once --contains x --invert", 1, "not a regular file"},
		{empty, "--non-empty --stable-for 5ms --interval 2ms --timeout 50ms", 124, "empty"},
		{full, "--non-empty --stable-for 5ms --interval 2ms --timeout 2s", 0, "stable"},
	} {
		t.Run(filepath.Base(tc.path)+" "+tc.flags, func(t *testing.T) {
			marker := filepath.Join(t.TempDir(), "执行次数")
			args := append([]string{"--json", "file", tc.path}, strings.Fields(tc.flags)...)
			args = append(args, "--", os.Args[0], "-test.run=^TestWaitxRuntimeHelper$", "--", "mark", marker)
			out, diagnostic, exit := runCLI(args...)
			var env output.Envelope
			if json.Unmarshal([]byte(out), &env) != nil || env.Result == nil || exit != tc.exit ||
				env.OK != (exit == 0) || (env.Result.Exec != nil) != env.OK || env.Result.Satisfied != env.OK ||
				env.Result.LastMessage != tc.message || env.Result.NonEmpty != strings.Contains(tc.flags, "--non-empty") ||
				strings.Contains(out, `"non_empty"`) != env.Result.NonEmpty {
				t.Fatalf("退出 %d，结果 %s，诊断 %s", exit, out, diagnostic)
			}
			data, err := os.ReadFile(marker)
			if tc.exit == 0 {
				if err != nil || string(data) != "x" {
					t.Fatalf("应只执行一次，标记 %q，错误 %v", data, err)
				}
			} else if !os.IsNotExist(err) {
				t.Fatalf("不应执行，标记 %q，错误 %v", data, err)
			}
		})
	}
}

func TestFileConditionUsage(t *testing.T) {
	for _, args := range [][]string{
		{"file", ".", "--contains", "x"}, {"http", "http://127.0.0.1:1"},
		{"file", ".", "--invert", "--stable-for", "1s"},
	} {
		raw, _, code := runCLI(append([]string{"--json", "--non-empty"}, args...)...)
		var env output.Envelope
		if code != 2 || json.Unmarshal([]byte(raw), &env) != nil || env.OK || env.Result != nil || env.Error == nil {
			t.Fatalf("参数 %q，退出 %d，结果 %s", args, code, raw)
		}
	}
}

func TestProcessConditionProgress(t *testing.T) {
	for _, tc := range []struct {
		args []string
		want string
	}{
		{[]string{"pid", "2147483647"}, "等待 PID 退出"},
		{[]string{"--invert", "pid", "2147483647"}, "等待 PID 出现"},
		{[]string{"name", "waitx-missing"}, "等待同名进程出现"},
		{[]string{"--invert", "name", "waitx-missing"}, "等待同名进程全部退出"},
	} {
		_, diagnostic, _ := runCLI(append([]string{"--timeout", "30ms"}, tc.args...)...)
		if !strings.Contains(diagnostic, tc.want) {
			t.Fatalf("参数 %q 缺少 %s，诊断 %s", tc.args, tc.want, diagnostic)
		}
	}
}
