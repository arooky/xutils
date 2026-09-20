package cli

import (
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

// TestExampleContract 覆盖 --help 六条示例（设计文档 §2.4 / conventions §6）。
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

	t.Run("example3_snapshot_scope_path", func(t *testing.T) {
		out, errb, exit := runCLI("snapshot", "--scope", "path", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "tools    0/0 found") || !strings.Contains(out, "env      0/0 set") {
			t.Errorf("stdout 应含 0/0：%q", out)
		}
		raw, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		var doc core.Document
		if err := json.Unmarshal(raw, &doc); err != nil {
			t.Fatal(err)
		}
		if len(doc.Tools) != 0 || len(doc.Env) != 0 {
			t.Fatalf("scope path 应空 tools/env：%d %d", len(doc.Tools), len(doc.Env))
		}
	})

	t.Run("example4_diff_scope_path", func(t *testing.T) {
		if _, _, exit := runCLI("snapshot", "before.json"); exit != 0 {
			t.Fatal(exit)
		}
		if _, _, exit := runCLI("snapshot", "after.json"); exit != 0 {
			t.Fatal(exit)
		}
		doc, e := core.ReadDocument("after.json")
		if e != nil {
			t.Fatal(e)
		}
		if len(doc.Env) > 0 {
			doc.Env[0].Set = !doc.Env[0].Set
		}
		if e := core.WriteDocument("after.json", doc); e != nil {
			t.Fatal(e)
		}
		out, errb, exit := runCLI("diff", "--scope", "path", "before.json", "after.json")
		if exit != core.ExitOK {
			t.Fatalf("只比较 PATH 应忽略 env 差异：exit=%d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "identical  true") {
			t.Errorf("stdout 应含 identical：%q", out)
		}
	})

	t.Run("example5_snapshot_probe_version", func(t *testing.T) {
		out, errb, exit := runCLI("snapshot", "--scope", "tools", "--probe-version", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		raw, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		var doc core.Document
		if err := json.Unmarshal(raw, &doc); err != nil {
			t.Fatal(err)
		}
		if len(doc.Tools) != len(core.ToolCatalog) || len(doc.Env) != 0 {
			t.Fatalf("scope tools：tools=%d env=%d", len(doc.Tools), len(doc.Env))
		}
		for _, tool := range doc.Tools {
			if !tool.Found && tool.Version != nil {
				t.Fatalf("未找到必须 version=null：%+v", tool)
			}
		}
		jout, _, jexit := runCLI("--json", "snapshot", "--scope", "tools", "--probe-version", "env2.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "snapshot" || env.Version != "0.4.0" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("example6_snapshot_tools_file", func(t *testing.T) {
		if err := os.WriteFile("extra.txt", []byte("# extra\n\ngit\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		out, errb, exit := runCLI("snapshot", "--scope", "tools", "--tools-file", "extra.txt", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		raw, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		var doc core.Document
		if err := json.Unmarshal(raw, &doc); err != nil {
			t.Fatal(err)
		}
		if len(doc.Tools) != len(core.ToolCatalog) || len(doc.Env) != 0 {
			t.Fatalf("git 已在冻结清单，追加后仍 10 项：tools=%d env=%d", len(doc.Tools), len(doc.Env))
		}
		if doc.Tools[0].Name != "git" {
			t.Fatalf("冻结清单仍在前：%+v", doc.Tools[0])
		}
		jout, _, jexit := runCLI("--json", "snapshot", "--scope", "tools", "--tools-file", "extra.txt", "env2.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "snapshot" || env.Version != "0.4.0" {
			t.Fatalf("%+v", env)
		}
	})
}
