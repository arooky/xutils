package cli

import (
	"bytes"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

func runStdin(t *testing.T, stdin string, args ...string) (stdout, stderr string, exit int) {
	t.Helper()
	var outBuf, errBuf bytes.Buffer
	exit = runWith(args, &outBuf, &errBuf, strings.NewReader(stdin), false, false)
	return normalizeSep(outBuf.String()), normalizeSep(errBuf.String()), exit
}

func TestManifestPathIdentity(t *testing.T) {
	t.Chdir(t.TempDir())
	const valid, raw = "中\ufffd.txt", "中\xff.txt"
	if err := os.WriteFile(valid, []byte("abc"), 0o600); err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS != "windows" {
		if err := os.WriteFile(raw, []byte("12345"), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	for _, sep := range []string{"\n", "\x00"} {
		args := []string{"--json", "-"}
		if sep == "\x00" {
			args = append([]string{"--read0"}, args...)
		}
		checkSize := func(path string, size int64) {
			t.Helper()
			out, diag, code := runStdin(t, path+sep, args...)
			var env output.Envelope
			if code != 0 || json.Unmarshal([]byte(out), &env) != nil || env.Result == nil ||
				len(env.Result.Paths) != 1 || env.Result.Paths[0].Bytes != size {
				t.Fatalf("路径 %q 统计错误 %d %q %q", path, code, out, diag)
			}
		}
		checkSize(valid, 3)
		if runtime.GOOS != "windows" {
			checkSize(raw, 5)
			continue
		}
		for _, input := range []string{raw + sep, valid + sep + raw, "missing" + sep + raw + sep + valid + sep} {
			out, diag, code := runStdin(t, input, args...)
			if code != core.ExitInvalidInput || !strings.Contains(out, `"invalid_input"`) ||
				!strings.Contains(out, `"result": null`) || !strings.Contains(diag, "UTF-8") {
				t.Fatalf("应在访问任何文件前拒绝 %q，得到 %d %q %q", input, code, out, diag)
			}
		}
	}
}

func TestRun_StdinDash_SynthesizesOneResult(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runStdin(t, "tree\n", "-")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0；stderr=%q", exit, stderr)
	}
	if stderr != "" {
		t.Errorf("stderr 应为空，实际 %q", stderr)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("人类轨应与位置路径相同，实际 %q", stdout)
	}
}

func TestRun_StdinDash_JSONSingleEnvelope(t *testing.T) {
	buildFixtureChdir(t)
	if err := os.MkdirAll("small", 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join("small", "s.txt"), bytes.Repeat([]byte("y"), 100), 0o644); err != nil {
		t.Fatal(err)
	}
	stdout, _, exit := runStdin(t, "tree\nsmall\n", "--json", "-")
	if exit != 0 {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	if strings.Count(stdout, `"tool"`) != 1 {
		t.Errorf("应只有一个 envelope，实际：%s", stdout)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatalf("JSON 解析失败：%v\n%s", err, stdout)
	}
	if !env.OK || env.Version != "0.9.6" || env.Result == nil || len(env.Result.Paths) != 2 {
		t.Fatalf("单个 envelope 的 paths 应对应两行输入：%+v", env)
	}
	if env.Result.Paths[0].Path != "tree" || env.Result.Paths[1].Path != "small" {
		t.Errorf("paths 应按输入顺序：%q %q", env.Result.Paths[0].Path, env.Result.Paths[1].Path)
	}
}

func TestRun_StdinDash_SkipEmptyLines(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runStdin(t, "\n\r\n  \ntree\n\n", "--bytes", "-")
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if stdout != "4600\ttree\n" {
		t.Errorf("空行应跳过，实际 %q", stdout)
	}
}

func TestRun_StdinDash_EmptyStdin(t *testing.T) {
	stdout, stderr, exit := runStdin(t, "", "-")
	if exit != 0 {
		t.Fatalf("空 stdin 退出码 = %d, 期望 0；stderr=%q", exit, stderr)
	}
	if stdout != "" {
		t.Errorf("空 stdin 人类轨应无输出，实际 %q", stdout)
	}
	jout, _, jexit := runStdin(t, "\n\n", "--json", "-")
	if jexit != 0 {
		t.Fatalf("仅空行 --json 退出码 = %d", jexit)
	}
	if !strings.Contains(jout, `"paths": []`) && !strings.Contains(jout, `"paths":[]`) {
		t.Errorf("空 stdin JSON paths 应为空数组：%s", jout)
	}
}

func TestRun_StdinDash_MixUsageError(t *testing.T) {
	buildFixtureChdir(t)
	for _, args := range [][]string{
		{"-", "tree"},
		{"tree", "-"},
		{"-", "-"},
	} {
		stdout, stderr, exit := runCLI(t, args...)
		if exit != core.ExitUsage {
			t.Errorf("%v 退出码 = %d, 期望 2", args, exit)
		}
		if stdout != "" {
			t.Errorf("%v 人类轨 stdout 应为空，实际 %q", args, stdout)
		}
		if !strings.Contains(stderr, "混用") {
			t.Errorf("%v stderr 应说明混用，实际 %q", args, stderr)
		}
	}
	stdout, _, exit := runCLI(t, "--json", "-", "tree")
	if exit != core.ExitUsage {
		t.Fatalf("--json 混用退出码 = %d, 期望 2", exit)
	}
	if !strings.Contains(stdout, `"usage_error"`) || !strings.Contains(stdout, `"result": null`) {
		t.Errorf("混用 JSON 应为 usage_error + result=null：%s", stdout)
	}
}

func TestRun_StdinDash_BOMAndCRLF(t *testing.T) {
	buildFixtureChdir(t)
	stdin := "\uFEFFtree\r\n"
	stdout, _, exit := runStdin(t, stdin, "--bytes", "-")
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if stdout != "4600\ttree\n" {
		t.Errorf("应剥 BOM 并接受 CRLF，实际 %q", stdout)
	}
}

func TestRun_WithoutDash_DoesNotReadStdin(t *testing.T) {
	buildFixtureChdir(t)
	// 不传 - 时 stdin 内容必须被忽略（v0.4 兼容：无参数统计 "."）。
	stdout, _, exit := runStdin(t, "does-not-exist\n", ".")
	if exit != 0 {
		t.Fatalf("不传 - 退出码 = %d", exit)
	}
	if !strings.Contains(stdout, "\t.") {
		t.Errorf("无 - 应统计位置路径，实际 %q", stdout)
	}
}

func TestStdinDashHelpers(t *testing.T) {
	if !stdinDash([]string{"-"}) {
		t.Error("单独 - 应为 stdin")
	}
	if stdinDash([]string{"-", "a"}) || stdinDash([]string{"."}) || stdinDash(nil) {
		t.Error("非单独 - 不应判定为 stdin")
	}
	if !stdinMixed([]string{"-", "a"}) || !stdinMixed([]string{"a", "-"}) || !stdinMixed([]string{"-", "-"}) {
		t.Error("混用应判定")
	}
	if stdinMixed([]string{"-"}) || stdinMixed([]string{"a"}) {
		t.Error("非混用不应判定")
	}
}

func TestRun_StdinDash_ThenJobs(t *testing.T) {
	buildFixtureChdir(t)
	j1, _, e1 := runStdin(t, "tree\n", "--json", "--jobs", "1", "-")
	j4, _, e4 := runStdin(t, "tree\n", "--json", "--jobs", "4", "-")
	if e1 != 0 || e4 != 0 {
		t.Fatalf("stdin+jobs 退出码 %d / %d", e1, e4)
	}
	if j1 != j4 {
		t.Errorf("stdin 收齐后再 --jobs 4 应与 --jobs 1 JSON 相等")
	}
}

// 小型切分测试使用的便利收集器。命令入口始终调用 scanStdinPaths。
func readStdinPaths(r io.Reader, read0 bool) ([]string, error) {
	var paths []string
	err := scanStdinPaths(r, read0, func(path string) error { paths = append(paths, path); return nil })
	if err != nil {
		return nil, err
	}
	return paths, nil
}
