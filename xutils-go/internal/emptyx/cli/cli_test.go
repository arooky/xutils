package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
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
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "emptyx 0.4.0" {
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
	if env.Tool != "emptyx" || env.Command != "emptyx" || env.Version != "0.4.0" {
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
	if env.Version != "0.4.0" || env.Result == nil || env.Result.MaxDepth == nil || *env.Result.MaxDepth != 0 {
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
	if env.Result == nil || !env.Result.Follow || env.Version != "0.4.0" {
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

