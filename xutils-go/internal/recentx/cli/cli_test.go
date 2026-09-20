package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = Run(args, &out, &errb, false)
	return out.String(), errb.String(), exit
}

func TestHelpAndVersion(t *testing.T) {
	out, _, exit := runCLI("--help")
	if exit != 0 {
		t.Fatalf("help exit=%d", exit)
	}
	for _, s := range []string{
		"recentx samples/fixtures/tree",
		"recentx --json --top 3 samples/fixtures/tree",
		"recentx --max-depth 1 samples/fixtures/tree",
		"recentx --exclude build samples/fixtures/tree",
		"recentx --group samples/fixtures/tree",
		"recentx --time atime samples/fixtures/tree",
		"扫描成功（含 0 条命中）",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "recentx 0.4.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestUsageAndInvalid(t *testing.T) {
	out, _, exit := runCLI("--json", "--nope")
	if exit != core.ExitUsage {
		t.Fatalf("未知 flag exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "a", "b")
	if exit != core.ExitUsage {
		t.Fatalf("多余路径 exit=%d out=%s", exit, out)
	}

	out, _, exit = runCLI("--json", "")
	if exit != core.ExitInvalidInput {
		t.Fatalf("空路径 exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeInvalidInput {
		t.Fatalf("envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--within", "1h30m", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 within exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidWithin {
		t.Fatalf("within envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--top", "0", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 top exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidTop {
		t.Fatalf("top envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--max-depth", "-1", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 max-depth exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidMaxDepth {
		t.Fatalf("max-depth envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--exclude", "", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("空 exclude exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidExclude {
		t.Fatalf("empty exclude envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--exclude", "[", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 exclude exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidExclude {
		t.Fatalf("bad glob envelope=%+v", env)
	}
}

func TestJSONNotFound(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "no-such-recentx-path")
	out, _, exit := runCLI("--json", missing)
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNotFound {
		t.Fatalf("%+v", env)
	}
}

func TestQuietAndTop(t *testing.T) {
	root := t.TempDir()
	a := filepath.Join(root, "a.txt")
	b := filepath.Join(root, "b.txt")
	if err := os.WriteFile(a, []byte("a"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(b, []byte("b"), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Now().UTC()
	if err := os.Chtimes(a, now, now); err != nil {
		t.Fatal(err)
	}
	old := now.Add(-4 * time.Second)
	if err := os.Chtimes(b, old, old); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("-q", "--top", "1", root)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != a {
		t.Fatalf("quiet top=1 应只输出最新路径，得到 %q", out)
	}

	out, errb, exit = runCLI("--json", "--top", "1", root)
	if exit != 0 {
		t.Fatalf("json exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || env.Result.Count != 1 || env.Result.Top == nil || *env.Result.Top != 1 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Files[0].Path != a {
		t.Fatalf("json 最新应为 a.txt：%+v", env.Result.Files)
	}
}

func TestJSONMaxDepthAndExclude(t *testing.T) {
	root := t.TempDir()
	top := filepath.Join(root, "top.txt")
	nested := filepath.Join(root, "sub", "nested.txt")
	if err := os.MkdirAll(filepath.Dir(nested), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(top, []byte("t"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(nested, []byte("n"), 0o644); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("--json", "--max-depth", "0", root)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.4.0" || env.Result == nil || env.Result.MaxDepth == nil || *env.Result.MaxDepth != 0 {
		t.Fatalf("max_depth：%+v", env)
	}
	if env.Result.Exclude != nil {
		t.Fatalf("未指定 exclude 应为 null：%v", env.Result.Exclude)
	}
	if env.Result.Group || env.Result.Groups != nil {
		t.Fatalf("未指定 group 应为 false/null：group=%v groups=%v", env.Result.Group, env.Result.Groups)
	}
	if env.Result.Count != 1 || filepath.Base(env.Result.Files[0].Path) != "top.txt" {
		t.Fatalf("max-depth 0 结果：%+v", env.Result)
	}

	out, errb, exit = runCLI("--json", "--exclude", "sub", root)
	if exit != 0 {
		t.Fatalf("exclude exit=%d err=%q out=%s", exit, errb, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || len(env.Result.Exclude) != 1 || env.Result.Exclude[0] != "sub" {
		t.Fatalf("exclude 回显：%+v", env.Result)
	}
	if env.Result.Count != 1 || filepath.Base(env.Result.Files[0].Path) != "top.txt" {
		t.Fatalf("exclude sub 结果：%+v", env.Result)
	}
}

func TestJSONAndHumanGroup(t *testing.T) {
	root := t.TempDir()
	srcA := filepath.Join(root, "src", "a.txt")
	srcB := filepath.Join(root, "src", "b.txt")
	doc := filepath.Join(root, "docs", "n.md")
	if err := os.MkdirAll(filepath.Dir(srcA), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Dir(doc), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(srcA, []byte("a"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(srcB, []byte("b"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(doc, []byte("d"), 0o644); err != nil {
		t.Fatal(err)
	}
	now := time.Now().UTC().Truncate(time.Second)
	if err := os.Chtimes(srcA, now, now); err != nil {
		t.Fatal(err)
	}
	if err := os.Chtimes(doc, now.Add(-3*time.Second), now.Add(-3*time.Second)); err != nil {
		t.Fatal(err)
	}
	if err := os.Chtimes(srcB, now.Add(-6*time.Second), now.Add(-6*time.Second)); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("--json", "--group", root)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || !env.Result.Group || len(env.Result.Groups) != 2 {
		t.Fatalf("应 2 组：%+v", env.Result)
	}
	if env.Result.Count != 3 || env.Result.Groups[0].Count+env.Result.Groups[1].Count != 3 {
		t.Fatalf("groups 应划分 files：%+v", env.Result)
	}
	if filepath.Base(env.Result.Groups[0].Dir) != "src" {
		t.Fatalf("最新文件在 src，第一组应为 src：%+v", env.Result.Groups)
	}

	out, errb, exit = runCLI("--group", "-q", root)
	if exit != 0 {
		t.Fatalf("human exit=%d err=%q", exit, errb)
	}
	if strings.Contains(out, "\t") {
		t.Fatalf("-q 不应含 mtime TAB：%q", out)
	}
	if !strings.Contains(out, filepath.Base(env.Result.Groups[0].Dir)) || !strings.Contains(out, "a.txt") {
		t.Fatalf("quiet group 应含目录行与基名：%q", out)
	}

	out, errb, exit = runCLI("--json", "--group", "--top", "1", root)
	if exit != 0 {
		t.Fatalf("top group exit=%d err=%q out=%s", exit, errb, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.Count != 1 || len(env.Result.Groups) != 1 || env.Result.Groups[0].Count != 1 {
		t.Fatalf("--top 1 后再分组应为全局 1 条：%+v", env.Result)
	}
	if filepath.Base(env.Result.Files[0].Path) != "a.txt" {
		t.Fatalf("全局最新应为 a.txt：%+v", env.Result.Files)
	}

	out, errb, exit = runCLI("--json", "--group", "--exclude", "docs", root)
	if exit != 0 {
		t.Fatalf("exclude group exit=%d err=%q", exit, errb)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	for _, g := range env.Result.Groups {
		if filepath.Base(g.Dir) == "docs" {
			t.Fatalf("exclude docs 后不应再有该组：%+v", env.Result.Groups)
		}
	}
	if env.Result.Count != 2 {
		t.Fatalf("exclude docs 应剩 src 两文件：%+v", env.Result)
	}
}

func TestTimeFlag(t *testing.T) {
	root := t.TempDir()
	a := filepath.Join(root, "a.txt")
	if err := os.WriteFile(a, []byte("a"), 0o644); err != nil {
		t.Fatal(err)
	}

	out, _, exit := runCLI("--json", "--time", "nope", root)
	if exit != core.ExitUsage {
		t.Fatalf("未知 --time exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("未知 --time envelope=%+v", env)
	}

	out, _, exit = runCLI("--json", "--time", "", root)
	if exit != core.ExitUsage {
		t.Fatalf("空 --time exit=%d out=%s", exit, out)
	}

	out, _, exit = runCLI("--json", "--time")
	if exit != core.ExitUsage {
		t.Fatalf("--time 缺值 exit=%d out=%s", exit, out)
	}

	defOut, errb, exit := runCLI(root)
	if exit != 0 {
		t.Fatalf("缺省 exit=%d err=%q", exit, errb)
	}
	mtimeOut, errb, exit := runCLI("--time", "mtime", root)
	if exit != 0 {
		t.Fatalf("--time mtime exit=%d err=%q", exit, errb)
	}
	if defOut != mtimeOut {
		t.Fatalf("缺省应与 --time mtime 人类轨一致：%q vs %q", defOut, mtimeOut)
	}

	jdef, errb, exit := runCLI("--json", root)
	if exit != 0 {
		t.Fatalf("json 缺省 exit=%d err=%q", exit, errb)
	}
	jmtime, errb, exit := runCLI("--json", "--time", "mtime", root)
	if exit != 0 {
		t.Fatalf("json --time mtime exit=%d err=%q", exit, errb)
	}
	if err := json.Unmarshal([]byte(jdef), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.TimeField != core.TimeMtime {
		t.Fatalf("缺省 time_field：%+v", env.Result)
	}
	if strings.Contains(jdef, `"atime"`) || strings.Contains(jdef, `"ctime"`) {
		t.Fatalf("缺省 JSON 不应含 atime/ctime 键：%s", jdef)
	}
	if jdef != jmtime {
		t.Fatalf("缺省 JSON 应与 --time mtime 一致")
	}

	jout, errb, exit := runCLI("--json", "--time", "ctime", root)
	if exit != 0 {
		t.Fatalf("ctime exit=%d err=%q out=%s", exit, errb, jout)
	}
	if err := json.Unmarshal([]byte(jout), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || env.Result.TimeField != core.TimeCtime {
		t.Fatalf("time_field 应为 ctime：%+v", env.Result)
	}
	if strings.Contains(jout, `"atime"`) {
		t.Fatalf("选用 ctime 时不应出现 atime 键：%s", jout)
	}
	if len(env.Result.Files) != 1 || env.Result.Files[0].Stamp == "" || env.Result.Files[0].CtimeStamp == "" {
		t.Fatalf("ctime 条应有 mtime+ctime：%+v", env.Result.Files)
	}

	hout, errb, exit := runCLI("--time", "ctime", root)
	if exit != 0 {
		t.Fatalf("human ctime exit=%d err=%q", exit, errb)
	}
	line := strings.TrimSpace(hout)
	parts := strings.SplitN(line, "\t", 2)
	if len(parts) != 2 || parts[0] != env.Result.Files[0].CtimeStamp {
		t.Fatalf("人类轨第一列应为 ctime：%q json=%q", line, env.Result.Files[0].CtimeStamp)
	}
}

func TestWindowsSlashCLI(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows")
	}
	root := t.TempDir()
	p := filepath.Join(root, "x.txt")
	if err := os.WriteFile(p, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	slash := filepath.ToSlash(root)
	out, errb, exit := runCLI("--json", slash)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || env.Result.Count < 1 {
		t.Fatalf("%+v", env)
	}
}
