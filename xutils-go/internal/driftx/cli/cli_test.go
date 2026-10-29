package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
	"github.com/xutils/xutils-go/internal/driftx/output"
)

func runCLI(args ...string) (stdout, stderr string, exit int) {
	return runCLIWith(syntheticProbe(), args...)
}

func runCLIWith(probe core.Probe, args ...string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	exit = RunWith(args, &out, &errb, false, probe)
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
		"driftx snapshot --scope path env.json",
		"driftx diff --scope path before.json after.json",
		"driftx snapshot --scope tools --probe-version env.json",
		"driftx snapshot --scope tools --tools-file extra.txt env.json",
		"driftx check env.json",
		"driftx check --scope path env.json",
		"driftx check --scope tools --probe-version --tools-file extra.txt env.json",
		"部分基线必须使用采集时匹配的",
		"不会从空数组猜测",
		"退出码",
	} {
		if !strings.Contains(out, s) {
			t.Errorf("help 缺少 %q", s)
		}
	}
	out, errb, exit := runCLI("-V")
	if exit != 0 || strings.TrimSpace(out) != "driftx 0.5.0" {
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
		{"unknown scope", []string{"--json", "snapshot", "--scope", "dotnet", "x.json"}, core.ExitUsage, core.CodeUsageError},
		{"empty scope", []string{"--json", "snapshot", "--scope", ",", "x.json"}, core.ExitUsage, core.CodeUsageError},
		{"tools-file missing value", []string{"--json", "snapshot", "--tools-file"}, core.ExitUsage, core.CodeUsageError},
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
	if !env.OK || env.Tool != "driftx" || env.Command != "snapshot" || env.Version != "0.5.0" {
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
	if len(rep.Scope) != 3 || rep.Scope[0] != "path" {
		t.Fatalf("缺省 scope=%v", rep.Scope)
	}
	for _, tool := range rep.Snapshot.Tools {
		if tool.Version != nil {
			t.Fatalf("缺省不得探测：%+v", tool)
		}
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

func TestScopeSnapshotPathOnly(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	out, errb, exit := runCLI("--json", "snapshot", "--scope", "path", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.SnapshotReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if len(rep.Scope) != 1 || rep.Scope[0] != "path" {
		t.Fatalf("scope=%v", rep.Scope)
	}
	if len(rep.Snapshot.Tools) != 0 || len(rep.Snapshot.Env) != 0 {
		t.Fatalf("未选中应空数组 tools=%d env=%d", len(rep.Snapshot.Tools), len(rep.Snapshot.Env))
	}
	if len(rep.Snapshot.Path) == 0 && rep.PathCount != 0 {
		t.Fatalf("path_count=%d path=%v", rep.PathCount, rep.Snapshot.Path)
	}
	if rep.ToolsTotal != 0 || rep.EnvTotal != 0 {
		t.Fatalf("totals tools=%d env=%d", rep.ToolsTotal, rep.EnvTotal)
	}

	out, errb, exit = runCLI("-q", "snapshot", "--scope", "path,tools", filepath.Join(dir, "pt.json"))
	if exit != 0 {
		t.Fatalf("comma exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) == "" {
		t.Fatal("quiet 应打印路径")
	}
	doc, e := core.ReadDocument(filepath.Join(dir, "pt.json"))
	if e != nil {
		t.Fatal(e)
	}
	if len(doc.Tools) != len(core.ToolCatalog) || len(doc.Env) != 0 {
		t.Fatalf("path,tools → tools=%d env=%d", len(doc.Tools), len(doc.Env))
	}

	out, errb, exit = runCLI("--json", "snapshot", "--scope", "env", "--scope", "path", filepath.Join(dir, "ep.json"))
	if exit != 0 {
		t.Fatalf("repeat exit=%d %s", exit, errb)
	}
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	raw, _ = json.Marshal(env.Result)
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if len(rep.Scope) != 2 || rep.Scope[0] != "path" || rep.Scope[1] != "env" {
		t.Fatalf("规范序 scope=%v", rep.Scope)
	}
	if len(rep.Snapshot.Tools) != 0 || len(rep.Snapshot.Env) != len(core.EnvCatalog) {
		t.Fatalf("path+env tools=%d env=%d", len(rep.Snapshot.Tools), len(rep.Snapshot.Env))
	}
}

func TestScopeDiffIgnoresUnselected(t *testing.T) {
	dir := t.TempDir()
	a := filepath.Join(dir, "a.json")
	b := filepath.Join(dir, "b.json")
	if _, _, exit := runCLI("snapshot", a); exit != 0 {
		t.Fatal(exit)
	}
	if _, _, exit := runCLI("snapshot", b); exit != 0 {
		t.Fatal(exit)
	}
	doc, e := core.ReadDocument(b)
	if e != nil {
		t.Fatal(e)
	}
	doc.Env = append(doc.Env, core.EnvEntry{Name: "JAVA_HOME", Set: true, Value: strCLI("changed-by-test")})
	if len(doc.Tools) > 0 {
		doc.Tools[0].Found = false
		doc.Tools[0].Path = nil
	}
	if e := core.WriteDocument(b, doc); e != nil {
		t.Fatal(e)
	}

	out, errb, exit := runCLI("--json", "diff", "--scope", "path", a, b)
	if exit != 0 {
		t.Fatalf("仅 PATH 应忽略 tools/env 差异：exit=%d out=%s err=%q", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK {
		t.Fatalf("应 identical：%+v", env)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.DiffReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if len(rep.Tools) != 0 || len(rep.Env) != 0 || !rep.Identical {
		t.Fatalf("%+v", rep)
	}
	if len(rep.Scope) != 1 || rep.Scope[0] != "path" {
		t.Fatalf("scope=%v", rep.Scope)
	}

	out, _, exit = runCLI("--json", "diff", a, b)
	if exit != core.ExitDiffer {
		t.Fatalf("缺省全开应检出差异：%d %s", exit, out)
	}
}

func strCLI(s string) *string { return &s }

func TestProbeVersionCLI(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	probe := syntheticProbe()
	var spawned []string
	probe.LookPath = func(name string) (string, error) {
		if name == "git" {
			return `C:\fake\git.exe`, nil
		}
		return "", os.ErrNotExist
	}
	probe.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		spawned = append(spawned, path+" "+strings.Join(args, " "))
		return core.VersionProbeResult{Line: "git version fixture"}
	}

	var out, errb bytes.Buffer
	exit := RunWith([]string{"--json", "snapshot", "--scope", "tools", "--probe-version", p}, &out, &errb, false, probe)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb.String(), out.String())
	}
	if len(spawned) != 1 || !strings.Contains(spawned[0], "--version") {
		t.Fatalf("spawn=%v", spawned)
	}
	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.SnapshotReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if len(rep.Snapshot.Tools) != len(core.ToolCatalog) {
		t.Fatalf("tools=%d", len(rep.Snapshot.Tools))
	}
	if !rep.Snapshot.Tools[0].Found || derefCLI(rep.Snapshot.Tools[0].Version) != "git version fixture" {
		t.Fatalf("git %+v", rep.Snapshot.Tools[0])
	}
	if rep.Snapshot.Tools[1].Found || rep.Snapshot.Tools[1].Version != nil {
		t.Fatalf("未找到 version 必须 null：%+v", rep.Snapshot.Tools[1])
	}

	spawned = nil
	out.Reset()
	errb.Reset()
	exit = RunWith([]string{"--json", "snapshot", "--scope", "tools", filepath.Join(dir, "n.json")}, &out, &errb, false, probe)
	if exit != 0 {
		t.Fatalf("无 probe exit=%d", exit)
	}
	if len(spawned) != 0 {
		t.Fatalf("缺省不得 spawn：%v", spawned)
	}
}

func TestDryRunPreservesExistingBytes(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	orig := []byte("{\n  \"keep\": true\n}\n")
	if err := os.WriteFile(p, orig, 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI("snapshot", "--dry-run", p)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if !strings.Contains(out, "written  false") {
		t.Fatalf("人类轨应 written false：%q", out)
	}
	got, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, orig) {
		t.Fatalf("dry-run 覆盖了原字节：%q", got)
	}
	out, _, exit = runCLI("--json", "snapshot", "--dry-run", p)
	if exit != 0 {
		t.Fatal(exit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.SnapshotReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if rep.Written || !rep.DryRun {
		t.Fatalf("%+v", rep)
	}
	got, err = os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, orig) {
		t.Fatalf("json dry-run 覆盖了原字节：%q", got)
	}
}

func TestProbeWarningSuppressedByQuietAndJSON(t *testing.T) {
	dir := t.TempDir()
	probe := syntheticProbe()
	probe.LookPath = func(name string) (string, error) {
		if name == "git" {
			return `C:\fake\git.exe`, nil
		}
		return "", os.ErrNotExist
	}
	probe.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		return core.VersionProbeResult{}
	}
	for _, args := range [][]string{
		{"-q", "snapshot", "--scope", "tools", "--probe-version", filepath.Join(dir, "q.json")},
		{"--json", "snapshot", "--scope", "tools", "--probe-version", filepath.Join(dir, "j.json")},
	} {
		var out, errb bytes.Buffer
		exit := RunWith(args, &out, &errb, false, probe)
		if exit != 0 {
			t.Fatalf("args=%v exit=%d out=%s err=%s", args, exit, out.String(), errb.String())
		}
		if strings.Contains(errb.String(), "version") || strings.Contains(out.String(), "无版本输出") {
			t.Fatalf("应抑制提示 args=%v stdout=%q stderr=%q", args, out.String(), errb.String())
		}
	}
}

func TestProbeVersionWarningOnStderr(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "env.json")
	probe := syntheticProbe()
	probe.LookPath = func(name string) (string, error) {
		if name == "git" {
			return `C:\hang\git.exe`, nil
		}
		return "", os.ErrNotExist
	}
	probe.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		return core.VersionProbeResult{TimedOut: true}
	}
	var out, errb bytes.Buffer
	exit := RunWith([]string{"snapshot", "--scope", "tools", "--probe-version", p}, &out, &errb, false, probe)
	if exit != 0 {
		t.Fatalf("exit=%d", exit)
	}
	if !strings.Contains(errb.String(), "超时") || !strings.Contains(errb.String(), "driftx:") {
		t.Fatalf("应有 stderr 警告：%q", errb.String())
	}
	if strings.Contains(out.String(), "超时") {
		t.Fatalf("警告不得进 stdout：%q", out.String())
	}
	doc, e := core.ReadDocument(p)
	if e != nil {
		t.Fatal(e)
	}
	if doc.Tools[0].Version != nil {
		t.Fatalf("超时 version=null：%+v", doc.Tools[0])
	}
}

func derefCLI(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

func TestToolsFileCLI(t *testing.T) {
	dir := t.TempDir()
	extra := filepath.Join(dir, "extra.txt")
	if err := os.WriteFile(extra, []byte("# comment\n\ngit\nrustc\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(dir, "env.json")
	probe := syntheticProbe()
	var looked []string
	probe.LookPath = func(name string) (string, error) {
		looked = append(looked, name)
		if name == "git" || name == "rustc" {
			return `C:\fake\` + name + `.exe`, nil
		}
		return "", os.ErrNotExist
	}

	var out, errb bytes.Buffer
	exit := RunWith([]string{"--json", "snapshot", "--scope", "tools", "--tools-file", extra, p}, &out, &errb, false, probe)
	if exit != 0 {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb.String(), out.String())
	}
	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.5.0" {
		t.Fatalf("version=%s", env.Version)
	}
	raw, _ := json.Marshal(env.Result)
	var rep core.SnapshotReport
	if err := json.Unmarshal(raw, &rep); err != nil {
		t.Fatal(err)
	}
	if len(rep.Snapshot.Tools) != len(core.ToolCatalog)+1 {
		t.Fatalf("tools=%d", len(rep.Snapshot.Tools))
	}
	last := rep.Snapshot.Tools[len(rep.Snapshot.Tools)-1]
	if last.Name != "rustc" || !last.Found {
		t.Fatalf("extra %+v", last)
	}
	gitCount := 0
	for _, n := range looked {
		if n == "git" {
			gitCount++
		}
	}
	if gitCount != 1 {
		t.Fatalf("looked=%v", looked)
	}

	missing := filepath.Join(dir, "no-such-tools.txt")
	out.Reset()
	errb.Reset()
	exit = RunWith([]string{"--json", "snapshot", "--scope", "path", "--tools-file", missing, filepath.Join(dir, "p.json")}, &out, &errb, false, probe)
	if exit != core.ExitNotFound {
		t.Fatalf("缺文件应 4：exit=%d out=%s", exit, out.String())
	}
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeNotFound {
		t.Fatalf("%+v", env)
	}

	// diff 忽略 --tools-file（即使文件不存在）
	a := filepath.Join(dir, "a.json")
	b := filepath.Join(dir, "b.json")
	if _, _, exit := runCLI("snapshot", "--scope", "path", a); exit != 0 {
		t.Fatal(exit)
	}
	if _, _, exit := runCLI("snapshot", "--scope", "path", b); exit != 0 {
		t.Fatal(exit)
	}
	_, errStr, exit := runCLI("diff", "--tools-file", missing, a, b)
	if exit != 0 {
		t.Fatalf("diff 应忽略 tools-file：exit=%d err=%q", exit, errStr)
	}
}

func TestToolsFileUTF8AndScopeSkip(t *testing.T) {
	dir := t.TempDir()
	bad := filepath.Join(dir, "bad.txt")
	if err := os.WriteFile(bad, []byte{0xef, 0xbb, 0xbf, 0xff, 'g', 'i', 't'}, 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("--json", "snapshot", "--scope", "path", "--tools-file", bad, filepath.Join(dir, "no.json"))
	if exit != core.ExitInvalidInput {
		t.Fatalf("非法 UTF-8 应 3：exit=%d %s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code != core.CodeInvalidPath {
		t.Fatalf("%+v", env.Error)
	}

	okf := filepath.Join(dir, "ok.txt")
	body := []byte{0xEF, 0xBB, 0xBF}
	body = append(body, []byte("git\rrustc\r\n")...)
	if err := os.WriteFile(okf, body, 0o644); err != nil {
		t.Fatal(err)
	}
	probe := syntheticProbe()
	probe.LookPath = func(name string) (string, error) {
		t.Fatalf("scope 不含 tools 不得 LookPath：%s", name)
		return "", os.ErrNotExist
	}
	probe.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		t.Fatalf("scope 不含 tools 不得 spawn")
		return core.VersionProbeResult{}
	}
	var stdout, stderr bytes.Buffer
	p := filepath.Join(dir, "path.json")
	exit = RunWith([]string{"snapshot", "--scope", "path", "--tools-file", okf, p}, &stdout, &stderr, false, probe)
	if exit != 0 {
		t.Fatalf("exit=%d err=%s", exit, stderr.String())
	}
	doc, e := core.ReadDocument(p)
	if e != nil {
		t.Fatal(e)
	}
	if len(doc.Tools) != 0 || len(doc.Env) != 0 {
		t.Fatalf("未选 tools/env 应为空数组 tools=%d env=%d", len(doc.Tools), len(doc.Env))
	}

	_, errStr, exit := runCLI("diff", "--tools-file", bad, p, p)
	if exit != 0 {
		t.Fatalf("diff 不得读取 tools-file：exit=%d err=%q", exit, errStr)
	}
}

func TestDiffOSArchHumanMatchesJSON(t *testing.T) {
	dir := t.TempDir()
	left := filepath.Join(dir, "left.json")
	right := filepath.Join(dir, "right.json")
	base := `{
  "schema": "driftx.snapshot.v1",
  "captured_at": "2026-01-01T00:00:00Z",
  "os": "windows",
  "arch": "amd64",
  "hostname": "a",
  "path_separator": ";",
  "path": ["C:\\A", "C:\\B"],
  "tools": [],
  "env": []
}`
	if err := os.WriteFile(left, []byte(base), 0o644); err != nil {
		t.Fatal(err)
	}
	meta := strings.Replace(base, `"hostname": "a"`, `"hostname": "b"`, 1)
	meta = strings.Replace(meta, "2026-01-01T00:00:00Z", "2099-01-01T00:00:00Z", 1)
	if err := os.WriteFile(right, []byte(meta), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit := runCLI("diff", "--scope", "path", left, right)
	if exit != 0 || !strings.Contains(out, "identical  true") {
		t.Fatalf("hostname/captured_at 不得计入：exit=%d %q", exit, out)
	}
	js, _, exit := runCLI("--json", "diff", "--scope", "path", left, right)
	if exit != 0 || !strings.Contains(js, `"identical": true`) {
		t.Fatalf("json 应一致：exit=%d %s", exit, js)
	}

	arch := strings.Replace(base, `"arch": "amd64"`, `"arch": "arm64"`, 1)
	arch = strings.Replace(arch, `"os": "windows"`, `"os": "linux"`, 1)
	if err := os.WriteFile(right, []byte(arch), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit = runCLI("diff", "--scope", "env", left, right)
	if exit != 1 || !strings.Contains(out, "os         changed") || !strings.Contains(out, "arch       changed") {
		t.Fatalf("人类轨应含 os/arch：exit=%d %q", exit, out)
	}
	js, _, exit = runCLI("--json", "diff", "--scope", "env", left, right)
	if exit != 1 || !strings.Contains(js, `"os_changed": true`) || !strings.Contains(js, `"arch_changed": true`) || !strings.Contains(js, `"identical": false`) {
		t.Fatalf("json 应含 os/arch：exit=%d %s", exit, js)
	}

	reordered := strings.Replace(base, `["C:\\A", "C:\\B"]`, `["C:\\B", "C:\\A"]`, 1)
	if err := os.WriteFile(right, []byte(reordered), 0o644); err != nil {
		t.Fatal(err)
	}
	out, _, exit = runCLI("diff", left, right)
	if exit != 1 || !strings.Contains(out, "reordered") {
		t.Fatalf("人类轨应顺序敏感：exit=%d %q", exit, out)
	}
	js, _, exit = runCLI("--json", "diff", left, right)
	if exit != 1 || !strings.Contains(js, `"reordered": true`) {
		t.Fatalf("json 应顺序敏感：%s", js)
	}
}
