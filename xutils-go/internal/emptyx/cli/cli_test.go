package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/emptyx/core"
	"github.com/xutils/xutils-go/internal/emptyx/output"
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
		"emptyx samples/fixtures/tree",
		"emptyx --json samples/fixtures/tree",
		"emptyx --kind file samples/fixtures/tree",
		"emptyx --max-depth 0 samples/fixtures/tree",
		"emptyx --exclude build samples/fixtures/tree",
		"emptyx -L samples/fixtures/tree",
		"扫描成功（含 0 条空项）",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	if strings.Contains(out, "--remove") || strings.Contains(strings.ToLower(out), "stdin") || strings.Contains(out, "标准输入") {
		t.Fatalf("帮助不应引入删除或 stdin：%s", out)
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "emptyx 0.4.3" {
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
}

func TestJSONNotFound(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "no-such-emptyx-path")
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

func TestJSONAndHumanFromTemp(t *testing.T) {
	root := t.TempDir()
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "n.txt"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("--json", root)
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil {
		t.Fatalf("%+v", env)
	}
	if env.Tool != "emptyx" || env.Command != "emptyx" || env.Version != "0.4.3" {
		t.Fatalf("header=%+v", env)
	}
	if env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 1 || len(env.Result.Items) != 2 {
		t.Fatalf("result=%+v", env.Result)
	}

	out, errb, exit = runCLI(root)
	if exit != core.ExitOK {
		t.Fatalf("human exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "file\t") || !strings.Contains(out, "dir\t") {
		t.Fatalf("人类轨应含 kind<TAB>：%q", out)
	}
	if strings.Contains(errb, "emptyx:") {
		t.Fatalf("默认 stderr 应空：%q", errb)
	}

	out, errb, exit = runCLI("-q", root)
	if exit != 0 {
		t.Fatalf("quiet exit=%d", exit)
	}
	if strings.Contains(out, "file\t") {
		t.Fatalf("-q 不应含 kind：%q", out)
	}
	if !strings.Contains(out, "z.txt") {
		t.Fatalf("-q 应含路径：%q", out)
	}

	_, errb, exit = runCLI("-v", "--no-color", root)
	if exit != 0 {
		t.Fatalf("verbose exit=%d", exit)
	}
	if !strings.Contains(errb, "visited") {
		t.Fatalf("-v 应写摘要：%q", errb)
	}
}

func TestNoColorFlagAccepted(t *testing.T) {
	root := t.TempDir()
	_, _, exit := runCLI("--no-color", root)
	if exit != 0 {
		t.Fatalf("--no-color exit=%d", exit)
	}
}

func TestKindFilterCLI(t *testing.T) {
	root := t.TempDir()
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	out, _, exit := runCLI("--json", "--kind", "file", root)
	if exit != core.ExitOK {
		t.Fatalf("--kind file exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 0 || len(env.Result.Items) != 1 || env.Result.Items[0].Kind != "file" {
		t.Fatalf("--kind file result=%+v", env.Result)
	}

	out, _, exit = runCLI("--json", "--kind", "dir", root)
	if exit != core.ExitOK {
		t.Fatalf("--kind dir exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.EmptyFiles != 0 || env.Result.EmptyDirs != 1 || len(env.Result.Items) != 1 || env.Result.Items[0].Kind != "dir" {
		t.Fatalf("--kind dir result=%+v", env.Result)
	}

	out, _, exit = runCLI("--json", "--kind", "file,dir", root)
	if exit != core.ExitOK {
		t.Fatalf("--kind file,dir exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 1 || len(env.Result.Items) != 2 {
		t.Fatalf("--kind file,dir result=%+v", env.Result)
	}

	out, _, exit = runCLI("--json", "--kind", "file", "--kind", "dir", root)
	if exit != core.ExitOK {
		t.Fatalf("重复 --kind exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 1 {
		t.Fatalf("--kind file --kind dir result=%+v", env.Result)
	}

	out, errb, exit := runCLI("--kind", "file", root)
	if exit != core.ExitOK {
		t.Fatalf("人类轨 --kind file exit=%d err=%q", exit, errb)
	}
	if !strings.Contains(out, "file\t") || strings.Contains(out, "dir\t") {
		t.Fatalf("人类轨 --kind file 应只有 file 行：%q", out)
	}

	out, _, exit = runCLI("--json", "--kind", "FILE")
	if exit != core.ExitUsage {
		t.Fatalf("非法 --kind exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("非法 --kind envelope=%+v", env)
	}
}

func TestJSONMaxDepthAndExclude(t *testing.T) {
	root := t.TempDir()
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(filepath.Join(root, "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "sub", "inner.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	out, errb, exit := runCLI("--json", "--max-depth", "0", root)
	if exit != core.ExitOK {
		t.Fatalf("max-depth 0 exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.4.3" || env.Result == nil || env.Result.MaxDepth == nil || *env.Result.MaxDepth != 0 {
		t.Fatalf("max_depth 回显：%+v", env)
	}
	if env.Result.Exclude != nil {
		t.Fatalf("未指定 exclude 应为 null：%v", env.Result.Exclude)
	}
	if env.Result.Follow {
		t.Fatalf("未指定 -L 时 follow 应为 false")
	}
	if env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 1 {
		t.Fatalf("max-depth 0 结果：%+v", env.Result)
	}
	for _, it := range env.Result.Items {
		if filepath.Base(it.Path) == "inner.txt" {
			t.Fatalf("max-depth 0 不应含 inner：%+v", env.Result.Items)
		}
	}

	out, errb, exit = runCLI("--json", "--exclude", "sub", root)
	if exit != core.ExitOK {
		t.Fatalf("exclude exit=%d err=%q out=%s", exit, errb, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || len(env.Result.Exclude) != 1 || env.Result.Exclude[0] != "sub" {
		t.Fatalf("exclude 回显：%+v", env.Result)
	}
	for _, it := range env.Result.Items {
		if filepath.Base(it.Path) == "inner.txt" {
			t.Fatalf("exclude sub 不应含 inner：%+v", env.Result.Items)
		}
	}
}

func TestInvalidMaxDepthAndExclude(t *testing.T) {
	out, _, exit := runCLI("--json", "--max-depth", "-1", ".")
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 max-depth exit=%d out=%s", exit, out)
	}
	var env output.Envelope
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
		t.Fatalf("非法 exclude envelope=%+v", env)
	}

	_, _, exit = runCLI("--max-depth")
	if exit != core.ExitUsage {
		t.Fatalf("--max-depth 缺值 exit=%d", exit)
	}
}

func TestJSONFollowFlag(t *testing.T) {
	root := t.TempDir()
	out, errb, exit := runCLI("--json", "-L", root)
	if exit != core.ExitOK {
		t.Fatalf("-L exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || !env.Result.Follow || env.Version != "0.4.3" {
		t.Fatalf("-L follow 回显：%+v", env)
	}

	out, errb, exit = runCLI("--json", "--follow", root)
	if exit != core.ExitOK {
		t.Fatalf("--follow exit=%d err=%q out=%s", exit, errb, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || !env.Result.Follow {
		t.Fatalf("--follow follow 回显：%+v", env.Result)
	}
}

func TestDashArgIsLiteralPath(t *testing.T) {
	if _, err := os.Lstat("-"); err == nil {
		t.Skip("工作目录已存在名为 - 的路径，无法断言该参数不存在")
	}
	for _, args := range [][]string{
		{"--json", "-"},
		{"--json", "--", "-"},
	} {
		out, _, exit := runCLI(args...)
		if exit != core.ExitNotFound {
			t.Fatalf("参数 - 应是字面路径 args=%v exit=%d out=%s", args, exit, out)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNotFound {
			t.Fatalf("args=%v envelope=%+v", args, env)
		}
		if strings.Contains(strings.ToLower(out), "stdin") || strings.Contains(env.Error.Message, "标准输入") {
			t.Fatalf("不应把 - 当成 stdin：%s", out)
		}
	}
}

func TestExitZeroWithAndWithoutEmptyItems(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "n.txt"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("--json", root)
	if exit != core.ExitOK {
		t.Fatalf("没有空项 exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || len(env.Result.Items) != 0 || env.Result.EmptyFiles != 0 || env.Result.EmptyDirs != 0 {
		t.Fatalf("没有空项仍应成功：%+v", env.Result)
	}
	human, _, exit := runCLI(root)
	if exit != core.ExitOK || strings.TrimSpace(human) != "" {
		t.Fatalf("没有空项时人类轨应为空 exit=%d out=%q", exit, human)
	}

	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit = runCLI("--json", root)
	if exit != core.ExitOK {
		t.Fatalf("发现空项 exit=%d out=%s", exit, out)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Result == nil || env.Result.EmptyFiles != 1 || len(env.Result.Items) != 1 {
		t.Fatalf("发现空项仍应成功：%+v", env.Result)
	}
}

func TestFilterComboHumanAndJSONSameItems(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "skip.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "blank.txt"), []byte(" \n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "sub", "inner.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	only := filepath.Join(root, "only-excluded")
	if err := os.Mkdir(only, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(only, "gone.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	args := []string{"--kind", "file", "--max-depth", "0", "--exclude", "skip.txt", "--exclude", "gone.txt", root}
	out, errb, exit := runCLI(append([]string{"--json"}, args...)...)
	if exit != core.ExitOK {
		t.Fatalf("json exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.4.3" || env.Result == nil || !env.OK {
		t.Fatalf("envelope=%+v", env)
	}
	if env.Result.MaxDepth == nil || *env.Result.MaxDepth != 0 || len(env.Result.Exclude) != 2 || env.Result.Follow {
		t.Fatalf("过滤回显：%+v", env.Result)
	}
	files, dirs := 0, 0
	for _, it := range env.Result.Items {
		switch it.Kind {
		case "file":
			files++
		case "dir":
			dirs++
		default:
			t.Fatalf("非法 kind %+v", it)
		}
		base := filepath.Base(it.Path)
		if base == "skip.txt" || base == "blank.txt" || base == "inner.txt" || base == "gone.txt" || base == "empty" || base == "only-excluded" {
			t.Fatalf("过滤组合不应包含 %s：%+v", base, env.Result.Items)
		}
	}
	if files != env.Result.EmptyFiles || dirs != env.Result.EmptyDirs || files+dirs != len(env.Result.Items) {
		t.Fatalf("计数与 items 不同源：%+v", env.Result)
	}
	if files != 1 || dirs != 0 || filepath.Base(env.Result.Items[0].Path) != "z.txt" {
		t.Fatalf("应只剩 z.txt：%+v", env.Result.Items)
	}

	human, _, exit := runCLI(args...)
	if exit != core.ExitOK {
		t.Fatalf("human exit=%d", exit)
	}
	lines := strings.Split(strings.TrimSuffix(human, "\n"), "\n")
	if len(lines) != len(env.Result.Items) {
		t.Fatalf("人类轨行数与 items 不一致 human=%q items=%+v", human, env.Result.Items)
	}
	for i, it := range env.Result.Items {
		want := it.Kind + "\t" + it.Path
		if lines[i] != want {
			t.Fatalf("人类轨第 %d 行=%q 与 JSON %q 不一致", i, lines[i], want)
		}
	}

	before, err := os.ReadFile(filepath.Join(root, "blank.txt"))
	if err != nil {
		t.Fatal(err)
	}
	if string(before) != " \n" {
		t.Fatalf("扫描改写了空白文件：%q", before)
	}
}

func makeDirLinkCLI(t *testing.T, link, target string) bool {
	t.Helper()
	if runtime.GOOS == "windows" {
		absTarget, err := filepath.Abs(target)
		if err != nil {
			t.Logf("Abs target 失败：%v", err)
			return false
		}
		cmd := exec.Command("cmd", "/c", "mklink", "/J", link, absTarget)
		if out, err := cmd.CombinedOutput(); err != nil {
			t.Logf("创建 junction 失败（%v）：%s", err, out)
			return false
		}
	} else if err := os.Symlink(target, link); err != nil {
		t.Logf("创建目录符号链接失败：%v", err)
		return false
	}
	t.Cleanup(func() { _ = os.Remove(link) })
	return true
}

func TestFollowCycleJSONAndHuman(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(real, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	root := filepath.Join(base, "root")
	if err := os.Mkdir(root, 0o755); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "via-link")
	if !makeDirLinkCLI(t, link, real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	out, errb, exit := runCLI("--json", "-L", "--kind", "file", root)
	if exit != core.ExitOK {
		t.Fatalf("跟随 exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Result == nil || !env.Result.Follow || env.Result.EmptyFiles != 1 || env.Result.EmptyDirs != 0 {
		t.Fatalf("跟随过滤：%+v", env.Result)
	}
	want := filepath.Join(root, "via-link", "z.txt")
	if len(env.Result.Items) != 1 || env.Result.Items[0].Path != want || env.Result.Items[0].Kind != "file" {
		t.Fatalf("JSON 应保留词法路径 %q，实际 %+v", want, env.Result.Items)
	}
	human, _, exit := runCLI("-L", "--kind", "file", root)
	if exit != core.ExitOK || human != "file\t"+want+"\n" {
		t.Fatalf("人类轨与 JSON 不一致 exit=%d out=%q", exit, human)
	}
}

func TestAncestorCyclePartialStillPrintsItems(t *testing.T) {
	loopRoot := t.TempDir()
	if err := os.WriteFile(filepath.Join(loopRoot, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	sub := filepath.Join(loopRoot, "sub")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	if !makeDirLinkCLI(t, filepath.Join(sub, "loop"), loopRoot) {
		t.Skip("本机无法创建指向祖先的目录链接，跳过")
	}
	out, _, exit := runCLI("--json", "-L", loopRoot)
	if exit != core.ExitPartial {
		t.Fatalf("祖先环 exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Result == nil || env.Error == nil || env.Error.Code != core.CodePartialFailure {
		t.Fatalf("部分失败 envelope=%+v", env)
	}
	if len(env.Result.Items) != 1 || filepath.Base(env.Result.Items[0].Path) != "z.txt" {
		t.Fatalf("部分失败仍应列出已发现项：%+v", env.Result.Items)
	}
	loops := 0
	for _, e := range env.Result.Errors {
		if e.Code == core.CodeSymlinkLoop {
			loops++
		}
	}
	if loops != 1 || env.Result.EmptyFiles != 1 {
		t.Fatalf("环与计数：%+v", env.Result)
	}
	human, errb, exit := runCLI("-L", loopRoot)
	if exit != core.ExitPartial || !strings.Contains(human, "file\t") || !strings.Contains(human, "z.txt") {
		t.Fatalf("人类轨部分失败仍应输出空文件 exit=%d out=%q err=%q", exit, human, errb)
	}
}
