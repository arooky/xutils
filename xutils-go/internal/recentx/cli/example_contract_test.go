package cli

import (
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func fixtureTree(t *testing.T) string {
	t.Helper()
	// 每次自建完整示例树，缺外部 samples 不得造成帮助契约跳过。
	root := filepath.Join(t.TempDir(), "samples", "fixtures", "tree")
	for i, rel := range []string{"src/main.cpp", "src/util.hpp", "src/parser/parser.cpp", "src/parser/lexer/token.cpp", "docs/README.md", "build/release-notes.md", "build/Debug/obj/x64/artifacts/app.tar.gz"} {
		writeAged(t, filepath.Join(root, filepath.FromSlash(rel)), time.Date(2026, 11, 22, 0, 0, 0, 0, time.UTC).Add(-time.Duration(i)*4*time.Second))
	}
	return root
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

// TestExampleContract 覆盖 --help 示例（设计文档 §2.5 / conventions §6）。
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
		if env.Tool != "recentx" || env.Command != "recentx" || env.Version != core.Version || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Top == nil || *env.Result.Top != 3 {
			t.Fatalf("top：%v", env.Result.Top)
		}
		if env.Result.Count != 3 || len(env.Result.Files) != 3 {
			t.Fatalf("files 应为 3 条：%+v", env.Result)
		}
		if env.Result.Count != len(env.Result.Files) {
			t.Fatalf("count=%d files=%d", env.Result.Count, len(env.Result.Files))
		}
		if env.Result.Group || env.Result.Groups != nil {
			t.Fatalf("无 --group 时 groups 应为 null：%+v", env.Result)
		}
		if env.Result.TimeField != core.TimeMtime {
			t.Fatalf("缺省 time_field 应为 mtime：%q", env.Result.TimeField)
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

	t.Run("example5_group", func(t *testing.T) {
		out, errb, exit := runCLI("--group", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) == "" {
			t.Fatal("--group 在 tree 夹具上应有命中")
		}
		slashOut := filepath.ToSlash(out)
		if !strings.Contains(slashOut, "/src") || !strings.Contains(slashOut, "/docs") {
			t.Fatalf("应含 src 与 docs 两块：%q", out)
		}
		for _, line := range strings.Split(out, "\n") {
			if strings.Contains(line, "\t") {
				parts := strings.SplitN(line, "\t", 2)
				if strings.ContainsAny(parts[1], `/\`) {
					t.Fatalf("分组文件行应为基名：%q", line)
				}
			}
		}

		jout, errb, exit := runCLI("--json", "--group", tree)
		if exit != core.ExitOK {
			t.Fatalf("json group 应 0，得到 %d out=%q err=%q", exit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || !env.Result.Group || env.Result.Groups == nil {
			t.Fatalf("group JSON：%+v", env.Result)
		}
		if strings.Contains(jout, `"group_by"`) || strings.Contains(jout, `"extension"`) {
			t.Fatalf("单独 --group 的 JSON 不得出现 group_by 或 extension：%s", jout)
		}
		if env.Result.Count != len(env.Result.Files) {
			t.Fatalf("count 应等于 files：%d vs %d", env.Result.Count, len(env.Result.Files))
		}
		grouped := 0
		var dirs []string
		for _, g := range env.Result.Groups {
			grouped += g.Count
			if g.Count != len(g.Files) {
				t.Fatalf("组 count：%+v", g)
			}
			dirs = append(dirs, filepath.ToSlash(g.Dir))
		}
		if grouped != env.Result.Count {
			t.Fatalf("groups 应划分 files：grouped=%d count=%d", grouped, env.Result.Count)
		}
		joined := strings.Join(dirs, "\n")
		if !strings.Contains(joined, "/src") || !strings.Contains(joined, "/docs") {
			t.Fatalf("JSON 组应含 src 与 docs：%v", dirs)
		}
	})

	t.Run("example6_time_atime", func(t *testing.T) {
		out, errb, exit := runCLI("--time", "atime", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) == "" {
			t.Fatal("tree 夹具应至少有一个普通文件")
		}
		linesSortedNewestFirst(t, out)

		jout, errb, exit := runCLI("--json", "--time", "atime", tree)
		if exit != core.ExitOK {
			t.Fatalf("json atime 应 0，得到 %d out=%q err=%q", exit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || env.Result.TimeField != core.TimeAtime {
			t.Fatalf("time_field 应为 atime：%+v", env.Result)
		}
		if strings.Contains(jout, `"ctime"`) {
			t.Fatalf("选用 atime 时不应出现 ctime 键：%s", jout)
		}
		if len(env.Result.Files) == 0 {
			t.Fatal("应有 files")
		}
		for _, f := range env.Result.Files {
			if f.Stamp == "" || f.AtimeStamp == "" {
				t.Fatalf("atime 条应同时有 mtime 与 atime：%+v", f)
			}
			if f.CtimeStamp != "" {
				t.Fatalf("不应填 ctime：%+v", f)
			}
		}
	})

	t.Run("example7_group_by_extension", func(t *testing.T) {
		out, errb, exit := runCLI("--group-by", "extension", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "\n.cpp\n") && !strings.HasPrefix(out, ".cpp\n") {
			t.Fatalf("应有 .cpp 组标题：%q", out)
		}
		if !strings.Contains(out, "\n.gz\n") && !strings.HasPrefix(out, ".gz\n") {
			t.Fatalf("app.tar.gz 应归入 .gz：%q", out)
		}
		if !strings.Contains(out, "app.tar.gz") {
			t.Fatalf("应列出 app.tar.gz：%q", out)
		}
		sawFull := false
		for _, line := range strings.Split(out, "\n") {
			if !strings.Contains(line, "\t") || !strings.Contains(line, "app.tar.gz") {
				continue
			}
			parts := strings.SplitN(line, "\t", 2)
			if strings.ContainsAny(parts[1], `/\`) {
				sawFull = true
			}
		}
		if !sawFull {
			t.Fatalf("扩展名组内应是完整路径：%q", out)
		}

		jout, errb, exit := runCLI("--json", "--group-by", "extension", tree)
		if exit != core.ExitOK {
			t.Fatalf("json extension 应 0，得到 %d out=%q err=%q", exit, jout, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if env.Result == nil || !env.Result.Group || env.Result.GroupBy != core.GroupByExtension {
			t.Fatalf("group_by：%+v", env.Result)
		}
		if env.Result.Count != len(env.Result.Files) {
			t.Fatalf("count=%d files=%d", env.Result.Count, len(env.Result.Files))
		}
		grouped := 0
		var gz []string
		for _, g := range env.Result.Groups {
			grouped += g.Count
			if g.Dir != "" || g.Extension == nil {
				t.Fatalf("扩展名组不得使用 dir：%+v", g)
			}
			if *g.Extension == ".gz" {
				for _, f := range g.Files {
					gz = append(gz, filepath.ToSlash(f.Path))
				}
			}
			if *g.Extension == ".tar.gz" || *g.Extension == ".tar" {
				t.Fatalf("多重后缀应只取最后一段：%q", *g.Extension)
			}
		}
		if grouped != env.Result.Count {
			t.Fatalf("groups 应划分 files：grouped=%d count=%d", grouped, env.Result.Count)
		}
		joined := strings.Join(gz, "\n")
		if !strings.Contains(joined, "app.tar.gz") {
			t.Fatalf(".gz 组应含 app.tar.gz：%v", gz)
		}
	})

	t.Run("example8_group_by_directory", func(t *testing.T) {
		legacy, errb, exit := runCLI("--group", tree)
		if exit != core.ExitOK {
			t.Fatalf("legacy group 应 0，得到 %d err=%q", exit, errb)
		}
		out, errb, exit := runCLI("--group-by", "directory", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if out != legacy {
			t.Fatalf("--group-by directory 人类轨应与 --group 相同：\nexplicit=%q\nlegacy=%q", out, legacy)
		}

		jlegacy, errb, exit := runCLI("--json", "--group", tree)
		if exit != core.ExitOK {
			t.Fatalf("json legacy 应 0，得到 %d err=%q", exit, errb)
		}
		jout, errb, exit := runCLI("--json", "--group-by", "directory", tree)
		if exit != core.ExitOK {
			t.Fatalf("json directory 应 0，得到 %d err=%q", exit, errb)
		}
		const marker = "\n    \"group_by\": \"directory\","
		if !strings.Contains(jout, marker) {
			t.Fatalf("显式 directory 应写出 group_by：%s", jout)
		}
		if strings.Replace(jout, marker, "", 1) != jlegacy {
			t.Fatalf("除 group_by 外 JSON 应与单独 --group 相同")
		}
	})
}
