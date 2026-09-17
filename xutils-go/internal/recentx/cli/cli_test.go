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
		"扫描成功（含 0 条命中）",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "recentx 0.1.0" {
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
