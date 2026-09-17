package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func fixtureAppLog(t *testing.T) string {
	t.Helper()
	dir, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 8; i++ {
		candidate := filepath.Join(dir, "samples", "fixtures", "logx", "app.log")
		if st, err := os.Stat(candidate); err == nil && !st.IsDir() {
			return candidate
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			break
		}
		dir = parent
	}
	t.Skip("缺少 samples/fixtures/logx/app.log，请先运行 pwsh samples/generate.ps1")
	return ""
}

// TestExampleContract 覆盖 --help 两条示例（设计文档 §2.5 / conventions §6）。
func TestExampleContract(t *testing.T) {
	logPath := fixtureAppLog(t)

	t.Run("example1_timeline", func(t *testing.T) {
		out, errb, exit := runCLI(logPath)
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "started") || !strings.Contains(out, "connection refused") {
			t.Fatalf("stdout=%q", out)
		}
		if !strings.Contains(out, "\t") {
			t.Fatal("人类轨应为 timestamp<TAB>level<TAB>message")
		}
	})

	t.Run("example2_json_level_error", func(t *testing.T) {
		out, errb, exit := runCLI("--level", "error", "--json", logPath)
		if exit != core.ExitOK {
			t.Fatalf("退出码 = %d out=%q err=%q", exit, out, errb)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if env.Tool != "logx" || env.Command != "logx" || env.Version != "0.1.0" || !env.OK {
			t.Errorf("envelope 头部：%+v", env)
		}
		if env.Error != nil || env.Result == nil {
			t.Fatalf("result/error：%+v %+v", env.Result, env.Error)
		}
		if env.Result.Level == nil || *env.Result.Level != "error" {
			t.Fatalf("level=%v", env.Result.Level)
		}
		if env.Result.Matched != 2 {
			t.Fatalf("error+ 含续行应为 2，得到 %d", env.Result.Matched)
		}
		if env.Result.Events[0].Message != "connection refused" {
			t.Fatalf("events=%+v", env.Result.Events)
		}
	})
}
