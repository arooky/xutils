package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/emptyx/core"
	"github.com/xutils/xutils-go/internal/emptyx/output"
)

// demoTree 按设计文档 §2.4.1 建立示例输入：零字节/非空文件、空/非空目录、build 排除目标与嵌套子目录。
func demoTree(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	for _, dir := range []string{
		filepath.Join(root, "empty"),
		filepath.Join(root, "sub", "deeper"),
		filepath.Join(root, "build", "empty-cache"),
		filepath.Join(root, "full"),
	} {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	files := map[string][]byte{
		filepath.Join(root, "z.txt"):              nil,
		filepath.Join(root, "sub", "z.txt"):       nil,
		filepath.Join(root, "build", "empty.txt"): nil,
		filepath.Join(root, "n.txt"):              []byte("x"),
		filepath.Join(root, "sub", "n.txt"):       []byte("x"),
		filepath.Join(root, "full", "f.txt"):      []byte("x"),
	}
	for path, content := range files {
		if err := os.WriteFile(path, content, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return root
}

// nativeLines 把期望的行（用 / 书写）换成平台分隔符后按行拼接。
func nativeLines(lines ...string) string {
	native := make([]string, len(lines))
	for i, line := range lines {
		native[i] = strings.ReplaceAll(line, "/", string(filepath.Separator))
	}
	return strings.Join(native, "\n") + "\n"
}

// TestHelpExamples 覆盖 --help 六条示例（设计文档 §2.4 / conventions §6），在自建树中实际命中空项。
func TestHelpExamples(t *testing.T) {
	root := demoTree(t)
	t.Chdir(root)

	t.Run("kind_file", func(t *testing.T) {
		out, errb, exit := runCLI("--kind", "file", ".")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := nativeLines("file\tbuild/empty.txt", "file\tsub/z.txt", "file\tz.txt")
		if out != want {
			t.Fatalf("人类轨 = %q，期望 %q", out, want)
		}
	})

	t.Run("kind_dir_exclude_build", func(t *testing.T) {
		out, errb, exit := runCLI("--kind", "dir", "--exclude", "build", ".")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := nativeLines("dir\tempty", "dir\tsub/deeper")
		if out != want {
			t.Fatalf("人类轨 = %q，期望 %q", out, want)
		}
		if strings.Contains(out, "build") {
			t.Fatalf("--exclude build 不应检出 build 下空项：%q", out)
		}
	})

	t.Run("json_kind_file", func(t *testing.T) {
		out, errb, exit := runCLI("--json", "--kind", "file", ".")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "emptyx" || env.Command != "emptyx" || env.Version != "0.5.0" || !env.OK {
			t.Fatalf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.EmptyFiles != 3 || env.Result.EmptyDirs != 0 || len(env.Result.Items) != 3 {
			t.Fatalf("计数：%+v", env.Result)
		}
		if env.Result.Follow || env.Result.MaxDepth != nil || len(env.Result.Roots) != 1 || env.Result.Roots[0] != "." {
			t.Fatalf("回显：%+v", env.Result)
		}
		got := make([]string, 0, len(env.Result.Items))
		for _, it := range env.Result.Items {
			if it.Kind != "file" {
				t.Fatalf("--kind file 不应含 %+v", it)
			}
			got = append(got, strings.ReplaceAll(it.Path, "\\", "/"))
		}
		want := []string{"build/empty.txt", "sub/z.txt", "z.txt"}
		if strings.Join(got, ",") != strings.Join(want, ",") {
			t.Fatalf("items = %v，期望 %v", got, want)
		}
	})

	t.Run("max_depth_0", func(t *testing.T) {
		out, errb, exit := runCLI("--max-depth", "0", ".")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := nativeLines("dir\tempty", "file\tz.txt")
		if out != want {
			t.Fatalf("人类轨 = %q，期望 %q", out, want)
		}
	})

	t.Run("zero_kind_file", func(t *testing.T) {
		out, errb, exit := runCLI("-0", "--kind", "file", ".")
		want := filepath.FromSlash("build/empty.txt\x00sub/z.txt\x00z.txt\x00")
		if exit != core.ExitOK || errb != "" || out != want {
			t.Fatalf("退出=%d 清单=%q 期望=%q 错误=%q", exit, out, want, errb)
		}
	})

	t.Run("quiet_kind_dir", func(t *testing.T) {
		out, errb, exit := runCLI("-q", "--kind", "dir", ".")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		want := nativeLines("build/empty-cache", "empty", "sub/deeper")
		if out != want {
			t.Fatalf("quiet 轨 = %q，期望 %q", out, want)
		}
	})
}

// TestHelpExampleEmptyResultStillSucceeds 对应示例注释“没有零字节文件时 stdout 为空，退出码仍为 0”。
func TestHelpExampleEmptyResultStillSucceeds(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "n.txt"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	t.Chdir(root)
	out, errb, exit := runCLI("--kind", "file", ".")
	if exit != core.ExitOK {
		t.Fatalf("无空项应 0，得到 %d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "" {
		t.Fatalf("无空项 stdout 应空：%q", out)
	}
}
