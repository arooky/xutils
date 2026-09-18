package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func fixtureTree(t *testing.T) string {
	t.Helper()
	dir, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 8; i++ {
		candidate := filepath.Join(dir, "samples", "fixtures", "tree")
		if st, err := os.Stat(candidate); err == nil && st.IsDir() {
			return candidate
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			break
		}
		dir = parent
	}
	t.Skip("缺少 samples/fixtures/tree，请先运行 pwsh samples/generate.ps1")
	return ""
}

func parseStamp(t *testing.T, s string) time.Time {
	t.Helper()
	ts, err := time.Parse(time.RFC3339Nano, s)
	if err != nil {
		t.Fatalf("无法解析 mtime %q：%v", s, err)
	}
	return ts
}

func linesSortedNewestFirst(t *testing.T, stdout string) {
	t.Helper()
	lines := strings.Split(strings.TrimSpace(stdout), "\n")
	if len(lines) < 2 {
		return
	}
	var prev time.Time
	for i, line := range lines {
		parts := strings.SplitN(line, "\t", 2)
		if len(parts) != 2 || parts[0] == "" || parts[1] == "" {
			t.Fatalf("第 %d 行不是 mtime<TAB>path：%q", i+1, line)
		}
		ts := parseStamp(t, parts[0])
		if i > 0 && ts.After(prev) {
			t.Fatalf("未按 mtime 新→旧：%q 出现在 %q 之后", parts[0], prev.Format(time.RFC3339Nano))
		}
		prev = ts
	}
}

// TestExampleContract 覆盖 --help 四条示例（设计文档 §2.5 / conventions §6）。
func TestExampleContract(t *testing.T) {
	tree := fixtureTree(t)

	t.Run("example1_tree", func(t *testing.T) {
		out, errb, exit := runCLI(tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) == "" {
			t.Fatal("tree 夹具应至少有一个普通文件")
		}
		linesSortedNewestFirst(t, out)
	})

	t.Run("example2_json_top3", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--top", "3", tree)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "recentx" || env.Command != "recentx" || env.Version != "0.2.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Top == nil || *env.Result.Top != 3 {
			t.Fatalf("top：%v", env.Result.Top)
		}
		if env.Result.Count > 3 || len(env.Result.Files) > 3 {
			t.Fatalf("files 应 ≤3：%+v", env.Result)
		}
		if env.Result.Count != len(env.Result.Files) {
			t.Fatalf("count=%d files=%d", env.Result.Count, len(env.Result.Files))
		}
		for i := 1; i < len(env.Result.Files); i++ {
			cur := parseStamp(t, env.Result.Files[i].Stamp)
			prev := parseStamp(t, env.Result.Files[i-1].Stamp)
			if cur.After(prev) {
				t.Fatalf("JSON 未按 mtime 新→旧：%+v", env.Result.Files)
			}
		}
	})

	t.Run("example3_max_depth_1", func(t *testing.T) {
		out, errb, exit := runCLI("--max-depth", "1", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) == "" {
			t.Fatal("max-depth 1 在 tree 夹具上应有命中")
		}
		linesSortedNewestFirst(t, out)
		for _, line := range strings.Split(strings.TrimSpace(out), "\n") {
			parts := strings.SplitN(line, "\t", 2)
			if len(parts) != 2 {
				t.Fatalf("行不是 mtime<TAB>path：%q", line)
			}
			rel, err := filepath.Rel(tree, parts[1])
			if err != nil {
				t.Fatal(err)
			}
			if strings.Count(filepath.ToSlash(rel), "/") > 1 {
				t.Fatalf("深度应 ≤ 1：%q", parts[1])
			}
		}
		if !strings.Contains(out, "main.cpp") || !strings.Contains(out, "README.md") || !strings.Contains(out, "release-notes.md") {
			t.Fatalf("应含深度 1 的三份文件：%q", out)
		}
		if strings.Contains(out, "parser.cpp") || strings.Contains(out, "lexer") {
			t.Fatalf("不应含更深文件：%q", out)
		}
	})

	t.Run("example4_exclude_build", func(t *testing.T) {
		out, errb, exit := runCLI("--exclude", "build", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) == "" {
			t.Fatal("排除 build 后仍应有其它文件")
		}
		linesSortedNewestFirst(t, out)
		slashOut := filepath.ToSlash(out)
		if strings.Contains(slashOut, "/build/") || strings.Contains(strings.ToLower(slashOut), "\\build\\") {
			t.Fatalf("输出不应含 build 子树：%q", out)
		}
		if strings.Contains(out, "release-notes.md") || strings.Contains(out, "app.tar.gz") {
			t.Fatalf("build 内文件应被排除：%q", out)
		}
	})
}
