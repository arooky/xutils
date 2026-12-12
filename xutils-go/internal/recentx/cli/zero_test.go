package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func TestExampleZeroTop(t *testing.T) {
	tree := fixtureTree(t)
	out, diag, status := runCLI("--zero", "--top", "3", tree)
	want := ""
	for _, name := range []string{"src/main.cpp", "src/util.hpp", "src/parser/parser.cpp"} {
		want += filepath.Join(tree, name) + "\x00"
	}
	if status != 0 || diag != "" || out != want {
		t.Fatalf("清单不符：%d %q %q，期望 %q", status, out, diag, want)
	}
}

func TestZeroBytes(t *testing.T) {
	t.Chdir(t.TempDir())
	for _, args := range [][]string{{"-0"}, {"-q", "--zero"}, {"--zero", "--group=false"}} {
		if out, diag, code := runCLI(args...); code != 0 || diag != "" || out != "" {
			t.Fatalf("空目录：%d %q %q", code, out, diag)
		}
	}
	names := []string{"-", "-keep", "中文 space"}
	if runtime.GOOS != "windows" {
		names = append(names, "line\nbreak\r\t\\\xff")
	}
	for _, name := range names {
		if err := os.WriteFile(name, nil, 0600); err != nil {
			t.Fatal(err)
		}
		want := name
		if name == "-" {
			want = "./-"
		}
		out, diag, code := runCLI("-q0", "-vv")
		if code != 0 || diag != "" || out != want+"\x00" {
			t.Fatalf("路径 %q 字节不符：%d %q %q", name, code, out, diag)
		}
		if name == "-" {
			if out, diag, code = runCLI("-q"); code != 0 || diag != "" || out != "-\n" {
				t.Fatalf("原 quiet 轨被改动：%d %q %q", code, out, diag)
			}
		}
		if err := os.Remove(name); err != nil {
			t.Fatal(err)
		}
	}
}

func TestZeroConflict(t *testing.T) {
	for _, args := range [][]string{{"-0", "--group"}, {"--group-by", "directory", "--zero"}, {"-0", "--group-by", "extension"}, {"-0", "--json"}, {"--json", "--zero"}} {
		var out, diag bytes.Buffer
		code := run(args, &out, &diag, false, func(context.Context, core.ScanRequest) core.Outcome {
			t.Fatal("冲突时不应遍历")
			return core.Outcome{}
		})
		if code != 2 || !strings.Contains(diag.String(), "--zero") {
			t.Fatalf("%v 冲突：%d %q %q", args, code, out.String(), diag.String())
		}
		if slices.Contains(args, "--json") {
			var env output.Envelope
			if json.Unmarshal(out.Bytes(), &env) != nil || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUsageError {
				t.Fatalf("用法错误信封：%s", out.String())
			}
		} else if out.Len() != 0 {
			t.Fatalf("冲突输出 %q", out.String())
		}
	}
}

func TestZeroPartialAndInterrupt(t *testing.T) {
	for _, status := range []int{1, 130} {
		var out, diag bytes.Buffer
		code := run([]string{"-0", "-v"}, &out, &diag, true, func(context.Context, core.ScanRequest) core.Outcome {
			return core.Outcome{ExitCode: status, Report: &core.RecentReport{Files: []core.FileEntry{{Path: "a b"}, {Path: "dir/-"}}}, Err: &core.Error{Code: core.CodePartialFailure, Message: "部分失败"}}
		})
		if code != status || (status == 1 && (out.String() != "a b\x00dir/-\x00" || !strings.Contains(diag.String(), "部分失败"))) || (status == 130 && out.Len() != 0) {
			t.Fatalf("错误路径输出不符：%d %q %q", code, out.String(), diag.String())
		}
	}
}
