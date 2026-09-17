package cli

import (
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

// TestExampleContract 覆盖 --help 两条示例（设计文档 §2.4 / conventions §6）。
func TestExampleContract(t *testing.T) {
	dir := t.TempDir()
	t.Chdir(dir)

	t.Run("example1_snapshot_env_json", func(t *testing.T) {
		out, errb, exit := runCLI("snapshot", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		for _, want := range []string{"file     env.json", "written  true", "path     ", "tools    ", "env      "} {
			if !strings.Contains(out, want) {
				t.Errorf("stdout 应含 %q：%q", want, out)
			}
		}
		raw, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		var doc core.Document
		if err := json.Unmarshal(raw, &doc); err != nil {
			t.Fatal(err)
		}
		if doc.Schema != core.SnapshotSchema {
			t.Fatalf("schema=%s", doc.Schema)
		}
	})

	t.Run("example2_diff_before_after", func(t *testing.T) {
		if _, _, exit := runCLI("snapshot", "before.json"); exit != 0 {
			t.Fatal(exit)
		}
		if _, _, exit := runCLI("snapshot", "after.json"); exit != 0 {
			t.Fatal(exit)
		}
		out, errb, exit := runCLI("diff", "before.json", "after.json")
		if exit != core.ExitOK {
			t.Fatalf("两份本机快照应无差异：exit=%d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "identical  true") {
			t.Errorf("stdout 应含 identical：%q", out)
		}
		// 机器轨同源
		jout, _, jexit := runCLI("--json", "diff", "before.json", "after.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "diff" || env.Error != nil {
			t.Fatalf("%+v", env)
		}
	})
}
