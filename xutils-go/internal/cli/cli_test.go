package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// runCLI 以注入的 buffer 调用内部 run（stdoutIsTTY=false → 恒无色，golden 稳定；stderrIsTTY=false →
// 进度指示器不激活，C3：避免交互式终端下跑测试时进度写脏 buffer），
// 返回规范化后的 stdout/stderr（路径分隔符统一为 '/'）与退出码。
func runCLI(t *testing.T, args ...string) (stdout, stderr string, exit int) {
	t.Helper()
	var outBuf, errBuf bytes.Buffer
	exit = run(args, &outBuf, &errBuf, false, false)
	return normalizeSep(outBuf.String()), normalizeSep(errBuf.String()), exit
}

// normalizeSep 把 Windows 反斜杠分隔符统一为 '/'，消除跨平台差异（文档 §8.3）。
func normalizeSep(s string) string { return strings.ReplaceAll(s, "\\", "/") }

// buildFixtureChdir 在临时目录构造与 core 测试一致的已知字节树，并 chdir 进去，
// 使后续用相对路径 "tree" 调用，输出不含绝对路径、golden 跨平台稳定。
//
//	tree/{a.txt:500, b.txt:600, sub/c.txt:700, sub/deep/d.txt:800, other/e.txt:2000, empty/}
//	汇总 bytes=4600 files=5 dirs=5。
func buildFixtureChdir(t *testing.T) {
	t.Helper()
	dir := t.TempDir()
	write := func(rel string, size int) {
		p := filepath.Join(dir, rel)
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatalf("MkdirAll: %v", err)
		}
		if err := os.WriteFile(p, bytes.Repeat([]byte("x"), size), 0o644); err != nil {
			t.Fatalf("WriteFile: %v", err)
		}
	}
	write(filepath.Join("tree", "a.txt"), 500)
	write(filepath.Join("tree", "b.txt"), 600)
	write(filepath.Join("tree", "sub", "c.txt"), 700)
	write(filepath.Join("tree", "sub", "deep", "d.txt"), 800)
	write(filepath.Join("tree", "other", "e.txt"), 2000)
	if err := os.MkdirAll(filepath.Join(dir, "tree", "empty"), 0o755); err != nil {
		t.Fatalf("MkdirAll empty: %v", err)
	}
	t.Chdir(dir)
}

// ---- 退出码用例（文档 §8.4，0/2/3/4 跨平台；1/5 见 cli_unix_test.go）----

func TestRun_ExitOK(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "tree")
	if exit != core.ExitOK {
		t.Errorf("正常统计退出码 = %d, 期望 0", exit)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("stdout = %q, 期望 %q", stdout, "4.5 KiB\ttree\n")
	}
}

func TestRun_ExitUsage_NegativeDepth(t *testing.T) {
	buildFixtureChdir(t)
	_, _, exit := runCLI(t, "--max-depth", "-1", "tree")
	if exit != core.ExitUsage {
		t.Errorf("--max-depth 负值退出码 = %d, 期望 2", exit)
	}
}

func TestRun_ExitUsage_UnknownFlag(t *testing.T) {
	buildFixtureChdir(t)
	_, _, exit := runCLI(t, "--bogus-flag", "tree")
	if exit != core.ExitUsage {
		t.Errorf("未知 flag 退出码 = %d, 期望 2", exit)
	}
}

func TestRun_ExitInvalidInput_EmptyPath(t *testing.T) {
	buildFixtureChdir(t)
	_, _, exit := runCLI(t, "")
	if exit != core.ExitInvalidInput {
		t.Errorf("空字符串路径退出码 = %d, 期望 3", exit)
	}
}

func TestRun_ExitNotFound(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "does-not-exist")
	if exit != core.ExitNotFound {
		t.Errorf("顶层路径不存在退出码 = %d, 期望 4", exit)
	}
	if stdout != "" {
		t.Errorf("致命失败时 stdout 应为空（只放结果数据），实际 %q", stdout)
	}
	if !strings.Contains(stderr, "不存在") {
		t.Errorf("stderr 应含错误说明，实际 %q", stderr)
	}
}

func TestRun_ExitNotFound_JSON(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "does-not-exist")
	if exit != core.ExitNotFound {
		t.Errorf("退出码 = %d, 期望 4", exit)
	}
	// JSON 轨：result=null，error.code=not_found
	if !strings.Contains(stdout, `"ok": false`) || !strings.Contains(stdout, `"not_found"`) {
		t.Errorf("JSON envelope 应为 ok=false + not_found：%s", stdout)
	}
	if !strings.Contains(stdout, `"result": null`) {
		t.Errorf("致命失败 result 应为 null：%s", stdout)
	}
}

// ---- --help / --version（文档 §2.1/§2.4）----

func TestRun_Version(t *testing.T) {
	stdout, _, exit := runCLI(t, "--version")
	if exit != core.ExitOK || stdout != "sizex 0.9.0\n" {
		t.Errorf("--version stdout = %q exit = %d, 期望 'sizex 0.9.0' / 0", stdout, exit)
	}
	// -V 短标志等价
	stdout2, _, exit2 := runCLI(t, "-V")
	if exit2 != core.ExitOK || stdout2 != "sizex 0.9.0\n" {
		t.Errorf("-V stdout = %q exit = %d", stdout2, exit2)
	}
}

func TestRun_Help(t *testing.T) {
	for _, flag := range []string{"--help", "-h"} {
		stdout, _, exit := runCLI(t, flag)
		if exit != core.ExitOK {
			t.Errorf("%s 退出码 = %d, 期望 0", flag, exit)
		}
		// --help 必须含描述、用法、≥2 条示例（conventions §1.3）
		for _, want := range []string{"用法：", "sizex [选项] [路径...]", "常用任务示例：", "sizex .", "sizex --max-depth 1 --sort .", "sizex --top-files 10 .", "sizex --allocated --bytes .", "sizex --exclude build .", "sizex --top-files 5 --top-by allocated --json .", "--dedupe-hardlinks", "--jobs", "--read0", "统计口径与详细参考："} {
			if !strings.Contains(stdout, want) {
				t.Errorf("%s 输出缺少 %q", flag, want)
			}
		}
	}
}

// ---- 示例即契约（文档 §2.4 的 4 条 --help 示例，§8.5）----

func TestRun_Example1_HumanDefault(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "tree")
	if exit != 0 || stderr != "" {
		t.Fatalf("示例1 退出码 = %d stderr = %q, 期望 0 / 空", exit, stderr)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("示例1 stdout = %q", stdout)
	}
}

func TestRun_Example2_Bytes(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--bytes", "tree")
	if exit != 0 {
		t.Fatalf("示例2 退出码 = %d", exit)
	}
	if stdout != "4600\ttree\n" {
		t.Errorf("示例2 stdout = %q, 期望 '4600\\ttree'", stdout)
	}
}

func TestRun_Example3_MaxDepthSort(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--max-depth", "1", "--sort", "tree")
	if exit != 0 {
		t.Fatalf("示例3 退出码 = %d", exit)
	}
	want := "4.5 KiB\ttree\n" +
		"2.0 KiB\ttree/other\n" +
		"1.5 KiB\ttree/sub\n" +
		"0 B\ttree/empty\n"
	if stdout != want {
		t.Errorf("示例3 stdout =\n%q\n期望\n%q", stdout, want)
	}
}

func TestRun_Example4_JSON(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "tree")
	if exit != 0 {
		t.Fatalf("示例4 退出码 = %d", exit)
	}
	// 单数 result、paths 数组、tool/version/command、error=null、bytes/human 同源
	for _, want := range []string{
		`"tool": "sizex"`, `"version": "0.9.0"`, `"command": "sizex"`,
		`"ok": true`, `"result":`, `"paths":`, `"bytes": 4600`, `"allocated_bytes":`, `"hardlinks_deduped":`, `"human": "4.5 KiB"`, `"error": null`,
	} {
		if !strings.Contains(stdout, want) {
			t.Errorf("示例4 JSON 缺少 %q\n实际：%s", want, stdout)
		}
	}
	if strings.Contains(stdout, `"results"`) {
		t.Errorf("示例4 不应出现复数 results：%s", stdout)
	}
}

// ---- 选项行为 ----

func TestRun_Quiet_SuppressesChildren(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "-q", "-d", "1", "tree")
	if exit != 0 {
		t.Fatalf("-q 退出码 = %d", exit)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("-q 应只输出顶层行，实际 %q", stdout)
	}
}

func TestRun_Verbose_WritesStderrSummary(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "-v", "tree")
	if exit != 0 {
		t.Fatalf("-v 退出码 = %d", exit)
	}
	// stdout 结果轨不受 verbose 影响
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("-v 时 stdout 应不变，实际 %q", stdout)
	}
	if !strings.Contains(stderr, "统计完成") {
		t.Errorf("-v 应向 stderr 输出统计摘要，实际 %q", stderr)
	}
}

func TestRun_MultiPath_Sort(t *testing.T) {
	buildFixtureChdir(t)
	// 额外构造一个更小的目录 small/
	if err := os.MkdirAll("small", 0o755); err != nil {
		t.Fatalf("MkdirAll small: %v", err)
	}
	if err := os.WriteFile(filepath.Join("small", "s.txt"), bytes.Repeat([]byte("y"), 100), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	stdout, _, exit := runCLI(t, "--sort", "small", "tree")
	if exit != 0 {
		t.Fatalf("多路径退出码 = %d", exit)
	}
	lines := strings.Split(strings.TrimRight(stdout, "\n"), "\n")
	if len(lines) != 2 {
		t.Fatalf("多路径应输出 2 行，实际 %d 行：%q", len(lines), stdout)
	}
	// --sort：tree(4600) 应排在 small(100) 前（降序），尽管 small 在参数中靠前
	if !strings.HasSuffix(lines[0], "\ttree") || !strings.HasSuffix(lines[1], "\tsmall") {
		t.Errorf("--sort 多路径未按 bytes 降序：%q", stdout)
	}
}

func TestRun_DefaultPathIsCwd(t *testing.T) {
	buildFixtureChdir(t)
	// 省略路径 → 统计当前目录 "."（文档 §2）
	stdout, _, exit := runCLI(t)
	if exit != 0 {
		t.Fatalf("无参数退出码 = %d", exit)
	}
	if !strings.Contains(stdout, "\t.") {
		t.Errorf("无参数应统计当前目录 '.', 实际 %q", stdout)
	}
}

// ---- 颜色优先级（conventions §3.3、文档 §2.1）----

func TestColorFrom_Priority(t *testing.T) {
	// --no-color flag 最高优先级：即便 TTY 也不着色
	if colorFrom(true, true) {
		t.Error("--no-color=true 时应禁用颜色")
	}
	// NO_COLOR 环境变量次之
	t.Setenv("NO_COLOR", "1")
	if colorFrom(false, true) {
		t.Error("NO_COLOR 非空时应禁用颜色")
	}
	// 清除 NO_COLOR 后，非 TTY 仍禁用
	t.Setenv("NO_COLOR", "")
	if colorFrom(false, false) {
		t.Error("非 TTY 时应禁用颜色")
	}
	// 无 flag、无 NO_COLOR、且是 TTY → 着色
	if !colorFrom(false, true) {
		t.Error("TTY 且无禁用项时应着色")
	}
}

func TestRun_ExitInvalidInput_Jobs(t *testing.T) {
	buildFixtureChdir(t)
	for _, n := range []string{"0", "-1"} {
		_, stderr, exit := runCLI(t, "--jobs", n, "tree")
		if exit != core.ExitInvalidInput {
			t.Errorf("--jobs %s 退出码 = %d, 期望 3", n, exit)
		}
		if !strings.Contains(stderr, "--jobs") {
			t.Errorf("--jobs %s stderr 应说明非法 n：%q", n, stderr)
		}
	}
}

func TestRun_JobsDefaultEqualsJobs1(t *testing.T) {
	buildFixtureChdir(t)
	plain, _, e1 := runCLI(t, "--json", "tree")
	j1, _, e2 := runCLI(t, "--json", "--jobs", "1", "tree")
	if e1 != 0 || e2 != 0 {
		t.Fatalf("退出码 %d / %d", e1, e2)
	}
	if plain != j1 {
		t.Errorf("省略 --jobs 应与 --jobs 1 的 JSON 相等")
	}
}

func TestRun_Jobs1EqualsJobs4_JSON(t *testing.T) {
	buildFixtureChdir(t)
	j1, _, e1 := runCLI(t, "--json", "--jobs", "1", "--max-depth", "2", "tree")
	j4, _, e4 := runCLI(t, "--json", "--jobs", "4", "--max-depth", "2", "tree")
	if e1 != 0 || e4 != 0 {
		t.Fatalf("退出码 jobs1=%d jobs4=%d", e1, e4)
	}
	if j1 != j4 {
		t.Errorf("同一棵树 --jobs 1 与 --jobs 4 的 JSON 应相等：\n1=%s\n4=%s", j1, j4)
	}
}

func TestRun_Jobs1EqualsJobs4_SortHuman(t *testing.T) {
	buildFixtureChdir(t)
	h1, _, e1 := runCLI(t, "--jobs", "1", "--max-depth", "1", "--sort", "--bytes", "tree")
	h4, _, e4 := runCLI(t, "--jobs", "4", "--max-depth", "1", "--sort", "--bytes", "tree")
	if e1 != 0 || e4 != 0 {
		t.Fatalf("退出码 jobs1=%d jobs4=%d", e1, e4)
	}
	if h1 != h4 {
		t.Errorf("人类轨排序应与 --jobs 1 一致：\n1=%q\n4=%q", h1, h4)
	}
}
