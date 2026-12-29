package cli

import (
	"encoding/json"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

// runExample 使用完整合成 Probe。示例不得通过 DefaultProbe 探测真实 PATH 或读取真实环境。
func runExample(args ...string) (string, string, int) {
	return runCLIWith(syntheticProbe(), args...)
}

// TestExampleContract 覆盖 --help 示例（设计文档 §2.4 / conventions §6）。
func TestExampleContract(t *testing.T) {
	t.Run("example1_snapshot_env_json", func(t *testing.T) {
		t.Chdir(t.TempDir())
		out, errb, exit := runExample("snapshot", "env.json")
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
		if doc.Schema != core.StateSchema {
			t.Fatalf("schema=%s", doc.Schema)
		}
		if doc.Hostname != "driftx-fixture" || doc.OS != "linux" {
			t.Fatal("示例必须写合成探针的主机与系统，不能采集真实环境")
		}
		if len(doc.Path) != 2 || doc.Path[0] != "/synth/a" {
			t.Fatal("PATH 必须来自合成探针")
		}
	})

	t.Run("example2_diff_before_after", func(t *testing.T) {
		t.Chdir(t.TempDir())
		if _, _, exit := runExample("snapshot", "before.json"); exit != 0 {
			t.Fatal(exit)
		}
		if _, _, exit := runExample("snapshot", "after.json"); exit != 0 {
			t.Fatal(exit)
		}
		out, errb, exit := runExample("diff", "before.json", "after.json")
		if exit != core.ExitOK {
			t.Fatalf("两份本机快照应无差异：exit=%d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "identical  true") {
			t.Errorf("stdout 应含 identical：%q", out)
		}
		// 机器轨同源
		jout, _, jexit := runExample("--json", "diff", "before.json", "after.json")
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
		t.Chdir(t.TempDir())
		out, errb, exit := runExample("snapshot", "--scope", "path", "env.json")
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
		t.Chdir(t.TempDir())
		if _, _, exit := runExample("snapshot", "before.json"); exit != 0 {
			t.Fatal(exit)
		}
		if _, _, exit := runExample("snapshot", "after.json"); exit != 0 {
			t.Fatal(exit)
		}
		doc, e := core.ReadDocument("after.json")
		if e != nil {
			t.Fatal(e)
		}
		doc.EnvStates = append(doc.EnvStates, core.EnvState{Name: "SYNTH_NEW_KEY", State: "empty"})
		writeSnap(t, "after.json", doc)
		out, errb, exit := runExample("diff", "--scope", "path", "before.json", "after.json")
		if exit != core.ExitOK {
			t.Fatalf("只比较 PATH 应忽略 env 差异：exit=%d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "identical  true") {
			t.Errorf("stdout 应含 identical：%q", out)
		}
	})

	t.Run("example5_snapshot_probe_version", func(t *testing.T) {
		t.Chdir(t.TempDir())
		out, errb, exit := runExample("snapshot", "--scope", "tools", "--probe-version", "env.json")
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
			if tool.Name == "git" {
				if !tool.Found || tool.Version == nil || *tool.Version != "git version driftx-fixture" {
					t.Fatal("git 版本必须来自合成探针，不能探测真实 PATH")
				}
			}
		}
		jout, _, jexit := runExample("--json", "snapshot", "--scope", "tools", "--probe-version", "env2.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "snapshot" || env.Version != "0.13.0" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("example6_snapshot_tools_file", func(t *testing.T) {
		t.Chdir(t.TempDir())
		if err := os.WriteFile("extra.txt", []byte("# extra\n\ngit\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		out, errb, exit := runExample("snapshot", "--scope", "tools", "--tools-file", "extra.txt", "env.json")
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
		jout, _, jexit := runExample("--json", "snapshot", "--scope", "tools", "--tools-file", "extra.txt", "env2.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "snapshot" || env.Version != "0.13.0" {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("example7_check_baseline", func(t *testing.T) {
		t.Chdir(t.TempDir())
		if _, _, exit := runExample("snapshot", "env.json"); exit != 0 {
			t.Fatal(exit)
		}
		before, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		beforeNames := dirNames(t)
		out, errb, exit := runExample("check", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "baseline   env.json") || !strings.Contains(out, "current    current") || !strings.Contains(out, "identical  true") {
			t.Fatalf("stdout=%q", out)
		}
		after, err := os.ReadFile("env.json")
		if err != nil {
			t.Fatal(err)
		}
		if string(before) != string(after) {
			t.Fatal("check 不得修改基线")
		}
		if strings.Join(dirNames(t), "\n") != strings.Join(beforeNames, "\n") {
			t.Fatal("check 不得写出第二份快照或临时文件")
		}
		jout, _, jexit := runExample("--json", "check", "env.json")
		if jexit != 0 {
			t.Fatal(jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(jout), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Command != "check" || env.Version != "0.13.0" || env.Error != nil {
			t.Fatalf("%+v", env)
		}
	})

	t.Run("example8_check_scope_path", func(t *testing.T) {
		t.Chdir(t.TempDir())
		if _, _, exit := runExample("snapshot", "--scope", "path", "env.json"); exit != 0 {
			t.Fatal(exit)
		}
		out, errb, exit := runExample("check", "--scope", "path", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "identical  true") || !strings.Contains(out, "baseline   env.json") {
			t.Fatalf("stdout=%q", out)
		}
	})

	t.Run("example9_check_tools_probe_and_file", func(t *testing.T) {
		t.Chdir(t.TempDir())
		if err := os.WriteFile("extra.txt", []byte("# extra\n\nrustc\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		if _, _, exit := runExample("snapshot", "--scope", "tools", "--probe-version", "--tools-file", "extra.txt", "env.json"); exit != 0 {
			t.Fatal(exit)
		}
		out, errb, exit := runExample("check", "--scope", "tools", "--probe-version", "--tools-file", "extra.txt", "env.json")
		if exit != core.ExitOK {
			t.Fatalf("应 0，得到 %d out=%q err=%q", exit, out, errb)
		}
		if !strings.Contains(out, "current    current") || !strings.Contains(out, "identical  true") {
			t.Fatalf("stdout=%q", out)
		}
	})
}

func dirNames(t *testing.T) []string {
	t.Helper()
	entries, err := os.ReadDir(".")
	if err != nil {
		t.Fatal(err)
	}
	names := make([]string, 0, len(entries))
	for _, ent := range entries {
		names = append(names, ent.Name())
	}
	return names
}
