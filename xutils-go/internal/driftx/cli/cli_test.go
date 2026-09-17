package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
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
		"driftx snapshot env.json",
		"driftx diff before.json after.json",
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "driftx 0.1.0" {
		t.Fatalf("version out=%q err=%q exit=%d", out, errb, exit)
	}
}

func TestUsageErrors(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		errc string
	}{
		{"missing subcommand", []string{"--json"}, core.ExitUsage, core.CodeUsageError},
		{"unknown subcommand", []string{"--json", "apply", "x.json"}, core.ExitUsage, core.CodeUsageError},
		{"unknown flag", []string{"--json", "snapshot", "--nope", "x.json"}, core.ExitUsage, core.CodeUsageError},
		{"snapshot missing file", []string{"--json", "snapshot"}, core.ExitUsage, core.CodeUsageError},
		{"diff extra", []string{"--json", "diff", "a.json", "b.json", "c.json"}, core.ExitUsage, core.CodeUsageError},
		{"snapshot dash", []string{"--json", "snapshot", "-"}, core.ExitInvalidInput, core.CodeInvalidPath},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			out, _, exit := runCLI(c.args...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d out=%s", exit, c.code, out)
			}
			var env output.Envelope
			if err := json.Unmarshal([]byte(out), &env); err != nil {
				t.Fatalf("json: %v %s", err, out)
			}
			if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != c.errc {
				t.Fatalf("envelope=%+v", env)
			}
		})
	}
}

func TestJSONSnapshotAndDryRun(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	out, errb, exit := runCLI("--json", "snapshot", "--dry-run", p)
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if _, err := os.Stat(p); !os.IsNotExist(err) {
		t.Fatal("dry-run 不得写文件")
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Tool != "driftx" || env.Command != "snapshot" || env.Version != "0.1.0" {
		t.Fatalf("header=%+v", env)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.SnapshotReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if rep.Written || !rep.DryRun || rep.Snapshot == nil || rep.Snapshot.Schema != core.SnapshotSchema {
		t.Fatalf("%+v", rep)
	}
	if len(rep.Snapshot.Tools) != len(core.ToolCatalog) {
		t.Fatalf("tools=%d", len(rep.Snapshot.Tools))
	}
}

func TestFlagBeforeSubcommand(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	out, errb, exit := runCLI("--json", "snapshot", p)
	if exit != 0 {
		t.Fatalf("%d %s %s", exit, out, errb)
	}
	if _, err := os.Stat(p); err != nil {
		t.Fatal("应写出文件")
	}
}

func TestDiffIdenticalAndDiffer(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.json")
	b := filepath.Join(dir, "b.json")
	if _, _, exit := runCLI("snapshot", a); exit != 0 {
		t.Fatal(exit)
	}
	if _, _, exit := runCLI("snapshot", b); exit != 0 {
		t.Fatal(exit)
	}
	out, errb, exit := runCLI("diff", a, b)
	if exit != 0 {
		t.Fatalf("相同快照应 0：exit=%d out=%q err=%q", exit, out, errb)
	}
	if !strings.Contains(out, "identical  true") {
		t.Fatalf("%q", out)
	}

	// 改 PATH 制造差异（读-改-写是 I/O）。
	doc, e := core.ReadDocument(b)
	if e != nil {
		t.Fatal(e)
	}
	doc.Path = append(doc.Path, `Z:\driftx-only`)
	if e := core.WriteDocument(b, doc); e != nil {
		t.Fatal(e)
	}
	out, _, exit = runCLI("--json", "diff", a, b)
	if exit != core.ExitDiffer {
		t.Fatalf("有差异应 1：%d %s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeNotIdentical || env.Result == nil {
		t.Fatalf("%+v", env)
	}

	out, _, exit = runCLI("-q", "diff", a, b)
	if exit != 1 || !strings.Contains(out, "path + ") {
		t.Fatalf("quiet differ out=%q exit=%d", out, exit)
	}
}

func TestDiffMissingFile(t *testing.T) {
	_, errb, exit := runCLI("diff", filepath.Join(t.TempDir(), "no.json"), filepath.Join(t.TempDir(), "no2.json"))
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
}

func TestQuietSnapshotPathOnly(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	out, errb, exit := runCLI("-q", "snapshot", p)
	if exit != 0 {
		t.Fatal(exit)
	}
	if strings.TrimSpace(out) != p {
		t.Fatalf("quiet stdout=%q", out)
	}
	if strings.Contains(out, "written") {
		t.Fatalf("quiet 不应摘要：%q", out)
	}
	if strings.Contains(errb, "captured_at") {
		t.Fatalf("quiet 不应 verbose：%q", errb)
	}
}

func TestNoColorEnvDisablesColor(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	if colorFrom(false, true) {
		t.Fatal("NO_COLOR 应禁用颜色")
	}
	if colorFrom(true, true) {
		t.Fatal("--no-color 应禁用颜色")
	}
}

func TestStderrNotResult(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	out, errb, exit := runCLI("snapshot", p)
	if exit != 0 {
		t.Fatal(exit)
	}
	if strings.Contains(out, "driftx:") {
		t.Fatalf("stdout 不应有提示：%q", out)
	}
	_ = errb
}
