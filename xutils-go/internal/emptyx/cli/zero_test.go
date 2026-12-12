package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/emptyx/core"
	"github.com/xutils/xutils-go/internal/emptyx/output"
)

func TestZeroPaths(t *testing.T) {
	t.Chdir(t.TempDir())
	if err := os.Mkdir("a 空目录", 0o755); err != nil {
		t.Fatal(err)
	}
	names := []string{"-", "b 中文"}
	if runtime.GOOS != "windows" {
		names = append(names, "c\t换行\n\\\xff")
	}
	for _, name := range names {
		if err := os.WriteFile(name, nil, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	want := "./-\x00a 空目录\x00" + strings.Join(names[1:], "\x00") + "\x00"
	for _, args := range [][]string{{"-0"}, {"--zero", "-q", "-vv", ".", "-"}, {"-q0", "."}} {
		out, errb, exit := runCLI(args...)
		if exit != 0 || out != want || errb != "" {
			t.Errorf("%q 退出=%d 清单=%q 期望=%q 错误=%q", args, exit, out, want, errb)
		}
	}
	out, errb, exit := runCLI("-0", "-v", "-")
	if exit != 0 || out != "./-\x00" || !strings.Contains(errb, "visited") {
		t.Errorf("摘要应只在 stderr，退出=%d 清单=%q 错误=%q", exit, out, errb)
	}
	out, errb, exit = runCLI("-q", "-")
	if exit != 0 || out != "-\n" || errb != "" {
		t.Errorf("既有文本轨应保留字面路径，退出=%d 输出=%q 错误=%q", exit, out, errb)
	}
	out, errb, exit = runCLI("-0", "--kind", "dir", "-")
	if exit != 0 || out != "" || errb != "" {
		t.Errorf("零命中应输出零字节，退出=%d 清单=%q 错误=%q", exit, out, errb)
	}
	out, errb, exit = runCLI("-0", "-", "missing")
	if exit != core.ExitNotFound || out != "" || !strings.Contains(errb, "missing") {
		t.Errorf("顶层失败应无清单，退出=%d 清单=%q 错误=%q", exit, out, errb)
	}
}

func TestZeroJSONConflict(t *testing.T) {
	for _, args := range [][]string{{"-0", "--json", "missing"}, {"--json", "--zero", "--max-depth", "-1"}} {
		out, errb, exit := runCLI(args...)
		var env output.Envelope
		if exit != core.ExitUsage || json.Unmarshal([]byte(out), &env) != nil || env.OK || env.Result != nil ||
			env.Error == nil || env.Error.Code != core.CodeUsageError || !strings.Contains(errb, "--zero") || !strings.Contains(errb, "--json") {
			t.Errorf("%q 缺少用法错误，退出=%d 输出=%q 错误=%q", args, exit, out, errb)
		}
	}
}

func TestZeroPartialLoop(t *testing.T) {
	root := t.TempDir()
	good := filepath.Join(root, "z")
	if err := os.WriteFile(good, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if !makeDirLinkCLI(t, filepath.Join(root, "loop"), root) {
		t.Fatal("无法建立目录环夹具")
	}
	out, errb, exit := runCLI("-0", "-L", root)
	if exit != core.ExitPartial || out != good+"\x00" || !strings.Contains(errb, "部分路径无法读取") {
		t.Fatalf("循环应保留成功项，退出=%d 清单=%q 错误=%q", exit, out, errb)
	}
}
