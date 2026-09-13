package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/output"
)

// findSamplesTree 从包目录（internal/cli）上溯定位仓库根的 samples/fixtures/tree（D6 示例即契约夹具）。
// 未生成时 t.Skip 并提示先跑 samples/generate.ps1。
func findSamplesTree(t *testing.T) string {
	t.Helper()
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	// internal/cli → xutils-go → 仓库根。
	abs, err := filepath.Abs(filepath.Join(cwd, "..", "..", "..", "samples", "fixtures", "tree"))
	if err != nil {
		t.Fatalf("Abs: %v", err)
	}
	if fi, err := os.Stat(abs); err == nil && fi.IsDir() {
		return abs
	}
	t.Skip("未找到 samples/fixtures/tree，请先运行 samples/generate.ps1 生成夹具")
	return ""
}

// TestExampleContract 验证 --help 的 4 条示例即契约（D6）：对真实 samples/fixtures/tree 跑真实命令行，
// 只断言**结构与退出码**，不写死精确字节总数（规避 Windows CRLF / Unix LF 行尾导致的夹具字节漂移）。
func TestExampleContract(t *testing.T) {
	tree := findSamplesTree(t)

	run := func(args ...string) (string, int) {
		var out, errb bytes.Buffer
		exit := Run(args, &out, &errb, false)
		return out.String(), exit
	}

	// 示例 1：人类可读默认 → 退出码 0；单行「size\ttree」，TAB 分隔，顶层行回显输入路径。
	t.Run("human_default", func(t *testing.T) {
		out, exit := run(tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		lines := strings.Split(strings.TrimRight(out, "\n"), "\n")
		if len(lines) != 1 {
			t.Fatalf("应只有顶层 1 行，实际 %d 行：%q", len(lines), out)
		}
		if !strings.Contains(lines[0], "\t") {
			t.Errorf("人类轨应以 TAB 分隔：%q", lines[0])
		}
		if !strings.HasSuffix(lines[0], tree) {
			t.Errorf("顶层行应以输入路径结尾（逐字回显）：%q", lines[0])
		}
	})

	// 示例 2：--bytes → 退出码 0；size 段为整数。
	t.Run("bytes", func(t *testing.T) {
		out, exit := run("--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		f := strings.SplitN(strings.TrimRight(out, "\n"), "\t", 2)
		if len(f) != 2 {
			t.Fatalf("行格式异常：%q", out)
		}
		if _, err := strconv.ParseInt(f[0], 10, 64); err != nil {
			t.Errorf("--bytes 的 size 段应为整数：%q", f[0])
		}
	})

	// 示例 3：--max-depth 1 --sort → 退出码 0；首行为顶层，随后 children 按 bytes 降序。
	// 加 --bytes 便于数值断言（真实示例为人类可读，此处仅附加 --bytes 验证排序契约，不改结构）。
	t.Run("depth1_sort", func(t *testing.T) {
		out, exit := run("--max-depth", "1", "--sort", "--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		lines := strings.Split(strings.TrimRight(out, "\n"), "\n")
		if len(lines) < 2 {
			t.Fatalf("应含顶层行 + ≥1 子目录行，实际 %d 行：%q", len(lines), out)
		}
		if !strings.HasSuffix(lines[0], "\t"+tree) {
			t.Errorf("首行应为顶层路径：%q", lines[0])
		}
		var prev int64 = -1
		for i, ln := range lines[1:] {
			f := strings.SplitN(ln, "\t", 2)
			if len(f) != 2 {
				t.Fatalf("子行格式异常：%q", ln)
			}
			b, err := strconv.ParseInt(f[0], 10, 64)
			if err != nil {
				t.Fatalf("子行 size 非整数：%q", ln)
			}
			if prev >= 0 && b > prev {
				t.Errorf("children 未按 bytes 降序：第 %d 行 %d > 前一行 %d", i+2, b, prev)
			}
			prev = b
		}
	})

	// 示例 4：--json → 退出码 0；可解析，tool/version/command/ok/result.paths 齐备，bytes 为整数。
	t.Run("json", func(t *testing.T) {
		out, exit := run("--json", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatalf("JSON 解析失败：%v", err)
		}
		if env.Tool != "sizex" || env.Version == "" || env.Command != "sizex" {
			t.Errorf("envelope 头部异常：tool=%q version=%q command=%q", env.Tool, env.Version, env.Command)
		}
		if !env.OK || env.Error != nil {
			t.Errorf("成功时 ok 应为 true、error 应为 null：ok=%v error=%+v", env.OK, env.Error)
		}
		if env.Result == nil || len(env.Result.Paths) != 1 {
			t.Fatalf("result.paths 应含 1 个元素，实际 %+v", env.Result)
		}
		if env.Result.Paths[0].Bytes <= 0 {
			t.Errorf("bytes 应为正整数，实际 %d", env.Result.Paths[0].Bytes)
		}
		if env.Result.Paths[0].Human == "" {
			t.Errorf("human 字段应非空（与人类轨同源）")
		}
	})
}
