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

// TestExampleContract 覆盖 --help 六条示例（设计文档 §2.4 / conventions §6）。
func TestExampleContract(t *testing.T) {
	tree := fixtureTree(t)

	t.Run("example1_tree", func(t *testing.T) {
		out, errb, exit := runCLI(tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("tree 夹具无空项，stdout 应空：%q", out)
		}
	})

	t.Run("example2_json", func(t *testing.T) {
		out, errb, exit := runCLI("--json", tree)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "emptyx" || env.Command != "emptyx" || env.Version != "0.4.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.EmptyFiles != 0 || env.Result.EmptyDirs != 0 || len(env.Result.Items) != 0 {
			t.Fatalf("tree 夹具不应有空项：%+v", env.Result)
		}
	})

	t.Run("example3_kind_file", func(t *testing.T) {
		out, errb, exit := runCLI("--kind", "file", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("tree 夹具无空项，stdout 应空：%q", out)
		}
	})

	t.Run("example4_max_depth_0", func(t *testing.T) {
		out, errb, exit := runCLI("--max-depth", "0", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("tree 夹具无空项，stdout 应空：%q", out)
		}
	})

	t.Run("example5_exclude_build", func(t *testing.T) {
		out, errb, exit := runCLI("--exclude", "build", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("tree 夹具无空项，stdout 应空：%q", out)
		}
	})

	t.Run("example6_follow", func(t *testing.T) {
		out, errb, exit := runCLI("-L", tree)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if strings.TrimSpace(out) != "" {
			t.Errorf("tree 夹具无空项，stdout 应空：%q", out)
		}
	})
}
