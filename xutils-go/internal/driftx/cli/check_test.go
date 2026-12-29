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

func TestCheckIdenticalAndQuiet(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	p := syntheticProbe()
	if _, _, exit := runCLIWith(p, "snapshot", "--env-values", base); exit != 0 {
		t.Fatal(exit)
	}
	before := mustRead(t, base)
	names := dirNames(t)

	out, errb, exit := runCLIWith(p, "check", base)
	if exit != 0 {
		t.Fatalf("exit=%d out=%q err=%q", exit, out, errb)
	}
	want := "baseline   " + base + "\ncurrent    current\nidentical  true"
	if out != want+"\n" && out != want {
		t.Fatalf("人类轨=%q", out)
	}
	if !bytes.Equal(mustRead(t, base), before) {
		t.Fatal("基线字节变化")
	}
	if strings.Join(dirNames(t), "\n") != strings.Join(names, "\n") {
		t.Fatal("出现新文件")
	}
	if _, err := os.Stat(filepath.Join(dir, "current")); err == nil {
		t.Fatal("current 被写成路径")
	}

	q, _, exit := runCLIWith(p, "-q", "check", base)
	if exit != 0 || q != "" {
		t.Fatalf("quiet identical=%q exit=%d", q, exit)
	}

	jout, _, exit := runCLIWith(p, "--json", "check", base)
	if exit != 0 {
		t.Fatal(exit)
	}
	rep := decodeCheck(t, jout, true)
	if rep.Baseline != base || rep.ProbeVersion || rep.Diff == nil || !rep.Diff.Identical {
		t.Fatalf("%+v", rep)
	}
	if rep.Diff.Right != core.CurrentSide || rep.Diff.Left != base {
		t.Fatalf("左右标识=%s %s", rep.Diff.Left, rep.Diff.Right)
	}
	if rep.CapturedAt != "2026-10-29T12:00:00Z" {
		t.Fatalf("captured_at=%s", rep.CapturedAt)
	}
	if strings.Join(rep.Scope, ",") != "path,tools,env" {
		t.Fatalf("scope=%v", rep.Scope)
	}
}

func TestCheckDifferKeepsResult(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	p := syntheticProbe()
	if _, _, exit := runCLIWith(p, "snapshot", "--env-values", base); exit != 0 {
		t.Fatal(exit)
	}
	before := mustRead(t, base)
	p.LookupEnv = func(name string) (string, bool) {
		switch name {
		case "PATH":
			return "/synth/a:/synth/b", true
		case "HOME":
			return "/synth/other", true
		case "JAVA_HOME":
			return "", true
		default:
			return "", false
		}
	}
	out, _, exit := runCLIWith(p, "check", base)
	if exit != core.ExitDiffer || !strings.Contains(out, "identical  false") || !strings.Contains(out, "HOME  changed") {
		t.Fatalf("exit=%d out=%q", exit, out)
	}
	if !strings.Contains(out, "baseline   "+base) || !strings.Contains(out, "current    current") {
		t.Fatalf("未标明基线与 current：%q", out)
	}
	q, _, exit := runCLIWith(p, "-q", "check", base)
	if exit != 1 || strings.TrimSpace(q) != "env HOME" {
		t.Fatalf("quiet=%q exit=%d", q, exit)
	}
	jout, _, exit := runCLIWith(p, "--json", "check", base)
	if exit != 1 {
		t.Fatal(exit)
	}
	env := decodeEnvelope(t, jout)
	if env.OK || env.Command != "check" || env.Result == nil || env.Error == nil || env.Error.Code != core.CodeNotIdentical {
		t.Fatalf("%+v", env)
	}
	rep := decodeCheck(t, jout, false)
	if rep.Diff.Right != "current" || len(rep.Diff.Env) != 1 || rep.Diff.Env[0].Name != "HOME" {
		t.Fatalf("%+v", rep.Diff)
	}
	if !bytes.Equal(mustRead(t, base), before) {
		t.Fatal("有差异时也不得改基线")
	}
}

func TestCheckScopeAndNoInference(t *testing.T) {
	dir := t.TempDir()
	full := filepath.Join(dir, "full.json")
	p := syntheticProbe()
	if _, _, exit := runCLIWith(p, "snapshot", "--env-values", full); exit != 0 {
		t.Fatal(exit)
	}
	doc, e := core.ReadDocument(full)
	if e != nil {
		t.Fatal(e)
	}
	other := "/synth/other"
	doc.Env[1].Value = &other // HOME 是目录第 2 项
	if doc.Env[1].Name != "HOME" {
		t.Fatalf("env[1]=%s", doc.Env[1].Name)
	}
	writeSnap(t, full, doc)
	if _, _, exit := runCLIWith(p, "check", "--scope", "path", full); exit != 0 {
		t.Fatal("scope path 应忽略 env")
	}
	if _, _, exit := runCLIWith(p, "check", full); exit != 1 {
		t.Fatal("缺省全开应检出 env")
	}

	partial := filepath.Join(dir, "path-only.json")
	if _, _, exit := runCLIWith(p, "snapshot", "--scope", "path", partial); exit != 0 {
		t.Fatal(exit)
	}
	raw := mustRead(t, partial)
	if bytes.Contains(raw, []byte(`"scope"`)) {
		t.Fatal("v1 快照不应含 scope")
	}
	if _, _, exit := runCLIWith(p, "check", partial); exit != 1 {
		t.Fatal("空 tools/env 不能被猜成当时只采了 path")
	}
	jout, _, exit := runCLIWith(p, "--json", "check", "--scope", "path", partial)
	if exit != 0 {
		t.Fatalf("匹配 scope 应相同：%d %s", exit, jout)
	}
	if !bytes.Equal(mustRead(t, partial), raw) {
		t.Fatal("check 升级或改写了基线")
	}
	rep := decodeCheck(t, jout, true)
	if len(rep.Diff.Tools) != 0 || len(rep.Diff.Env) != 0 {
		t.Fatalf("未选中类不得出现差异：%+v", rep.Diff)
	}
}

func TestCheckPathReorderAndCase(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "win.json")
	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "windows", Arch: "amd64", Hostname: "old", PathSep: ";",
		Path: []string{`C:\B`, `C:\A`}, Tools: []core.ToolEntry{}, Env: []core.EnvEntry{},
	})
	p := windowsProbe(`C:\A;C:\B`)
	jout, _, exit := runCLIWith(p, "--json", "check", "--scope", "path", base)
	if exit != 1 {
		t.Fatalf("重排应有差异：%d %s", exit, jout)
	}
	rep := decodeCheck(t, jout, false)
	if !rep.Diff.Path.Reordered || len(rep.Diff.Path.Added) != 0 || len(rep.Diff.Path.Removed) != 0 {
		t.Fatalf("path=%+v", rep.Diff.Path)
	}
	q, _, exit := runCLIWith(p, "-q", "check", "--scope", "path", base)
	if exit != 1 || strings.TrimSpace(q) != "path reordered" {
		t.Fatalf("quiet=%q exit=%d", q, exit)
	}

	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "windows", Arch: "amd64", Hostname: "old", PathSep: ";",
		Path: []string{`C:\Tools`}, Tools: []core.ToolEntry{}, Env: []core.EnvEntry{},
	})
	p = windowsProbe(`c:/tools`)
	if _, _, exit := runCLIWith(p, "check", "--scope", "path", base); exit != 0 {
		t.Fatal("Windows 大小写与分隔符应视为相同")
	}

	unixBase := filepath.Join(dir, "unix.json")
	writeSnap(t, unixBase, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{"/Tools"}, Tools: []core.ToolEntry{}, Env: []core.EnvEntry{},
	})
	up := syntheticProbe()
	up.LookupEnv = func(name string) (string, bool) {
		if name == "PATH" {
			return "/tools", true
		}
		return "", false
	}
	if _, _, exit := runCLIWith(up, "check", "--scope", "path", unixBase); exit != 1 {
		t.Fatal("Unix 路径比较区分大小写")
	}
}

func TestCheckEnvMissingAndEmpty(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	empty := ""
	writeSnap(t, base, envOnlyDoc(core.EnvEntry{Name: "HOME", Set: true, Value: &empty}))
	p := syntheticProbe()
	p.LookupEnv = func(name string) (string, bool) {
		return "", false
	}
	jout, _, exit := runCLIWith(p, "--json", "check", "--scope", "env", base)
	if exit != 1 {
		t.Fatalf("空串与未设置应不同：%d %s", exit, jout)
	}
	rep := decodeCheck(t, jout, false)
	if len(rep.Diff.Env) != 1 || rep.Diff.Env[0].Change != core.ChangeOnlyLeft || rep.Diff.Env[0].Name != "HOME" {
		t.Fatalf("%+v", rep.Diff.Env)
	}

	writeSnap(t, base, envOnlyDoc(core.EnvEntry{Name: "HOME", Set: false, Value: nil}))
	if _, _, exit := runCLIWith(p, "check", "--scope", "env", base); exit != 0 {
		t.Fatal("两侧都未设置应相同")
	}
	writeSnap(t, base, envOnlyDoc(core.EnvEntry{Name: "HOME", Set: true, Value: &empty}))
	p.LookupEnv = func(name string) (string, bool) {
		if name == "HOME" {
			return "", true
		}
		return "", false
	}
	if _, _, exit := runCLIWith(p, "check", "--scope", "env", base); exit != 0 {
		t.Fatal("两侧都是空串应相同")
	}
}

func TestCheckExtraTool(t *testing.T) {
	dir := t.TempDir()
	extra := filepath.Join(dir, "extra.txt")
	if err := os.WriteFile(extra, []byte("# c\n\nrustc\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	base := filepath.Join(dir, "env.json")
	p := syntheticProbe()
	p.LookPath = func(name string) (string, error) {
		if name == "git" || name == "rustc" {
			return "/synth/bin/" + name, nil
		}
		return "", os.ErrNotExist
	}
	if _, _, exit := runCLIWith(p, "snapshot", "--scope", "tools", "--tools-file", extra, base); exit != 0 {
		t.Fatal(exit)
	}
	if _, _, exit := runCLIWith(p, "check", "--scope", "tools", "--tools-file", extra, base); exit != 0 {
		t.Fatal("相同工具表应无差异")
	}
	jout, _, exit := runCLIWith(p, "--json", "check", "--scope", "tools", base)
	if exit != 1 {
		t.Fatalf("缺少工具表应把额外工具算成只在基线：%d %s", exit, jout)
	}
	rep := decodeCheck(t, jout, false)
	found := false
	for _, c := range rep.Diff.Tools {
		if c.Name == "rustc" && c.Change == core.ChangeOnlyLeft {
			found = true
		}
	}
	if !found {
		t.Fatalf("tools=%+v", rep.Diff.Tools)
	}
}

func TestCheckVersionOffFailAndTimeout(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	old := "git version old"
	tools := make([]core.ToolEntry, len(core.ToolCatalog))
	for i, name := range core.ToolCatalog {
		tools[i] = core.ToolEntry{Name: name}
		if name == "git" {
			path := "/synth/bin/git"
			tools[i].Found = true
			tools[i].Path = &path
			tools[i].Version = &old
		}
	}
	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{}, Tools: tools, Env: []core.EnvEntry{},
	})
	p := syntheticProbe()
	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		t.Fatalf("未开 --probe-version 不得探测 %s %v", path, args)
		return core.VersionProbeResult{}
	}
	jout, _, exit := runCLIWith(p, "--json", "check", "--scope", "tools", base)
	if exit != 1 {
		t.Fatalf("null 不得冒充已知版本：%d %s", exit, jout)
	}
	rep := decodeCheck(t, jout, false)
	if rep.ProbeVersion || len(rep.Diff.Tools) != 1 || rep.Diff.Tools[0].Name != "git" {
		t.Fatalf("%+v", rep)
	}

	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		if path != "/synth/bin/git" || len(args) != 1 || args[0] != "--version" {
			t.Fatalf("只能探测刚解析的路径和冻结 argv：%s %v", path, args)
		}
		return core.VersionProbeResult{NonZero: true}
	}
	_, errb, exit := runCLIWith(p, "check", "--scope", "tools", "--probe-version", base)
	if exit != 1 || !strings.Contains(errb, "退出码非零") {
		t.Fatalf("失败应警告且仍有差异 exit=%d err=%q", exit, errb)
	}

	tools[0].Version = nil
	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{}, Tools: tools, Env: []core.EnvEntry{},
	})
	if _, _, exit := runCLIWith(p, "check", "--scope", "tools", "--probe-version", base); exit != 0 {
		t.Fatal("两侧版本都缺失应相同")
	}

	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		return core.VersionProbeResult{TimedOut: true}
	}
	known := "git version known"
	tools[0].Version = &known
	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{}, Tools: tools, Env: []core.EnvEntry{},
	})
	_, errb, exit = runCLIWith(p, "check", "--scope", "tools", "--probe-version", base)
	if exit != 1 || !strings.Contains(errb, "超时") {
		t.Fatalf("超时 exit=%d err=%q", exit, errb)
	}
	jout, _, exit = runCLIWith(p, "--json", "-v", "check", "--scope", "tools", "--probe-version", base)
	if exit != 1 || strings.Contains(jout, "超时") {
		t.Fatalf("json 不得把警告写入结果文本以外的提示；exit=%d", exit)
	}
}

func TestCheckBadBaselineBeforeCapture(t *testing.T) {
	dir := t.TempDir()
	bad := filepath.Join(dir, "bad.json")
	if err := os.WriteFile(bad, []byte("{"), 0o644); err != nil {
		t.Fatal(err)
	}
	missingTools := filepath.Join(dir, "no-tools.txt")
	p := bombProbe(t)
	jout, _, exit := runCLIWith(p, "--json", "--probe-version", "check", "--tools-file", missingTools, bad)
	if exit != core.ExitInvalidInput {
		t.Fatalf("坏基线应先拒绝：%d %s", exit, jout)
	}
	env := decodeEnvelope(t, jout)
	if env.Error == nil || env.Error.Code != core.CodeInvalidSnapshot || strings.Contains(env.Error.Message, "no-tools.txt") {
		t.Fatalf("%+v", env.Error)
	}

	jout, _, exit = runCLIWith(p, "--json", "check", "--tools-file", missingTools, filepath.Join(dir, "missing.json"))
	if exit != core.ExitNotFound {
		t.Fatalf("缺基线应 4：%d %s", exit, jout)
	}
	env = decodeEnvelope(t, jout)
	if env.Error == nil || !strings.Contains(env.Error.Message, "missing.json") || strings.Contains(env.Error.Message, "no-tools.txt") {
		t.Fatalf("%+v", env.Error)
	}

	sub := filepath.Join(dir, "dir")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	_, _, exit = runCLIWith(p, "check", sub)
	if exit != core.ExitInvalidInput {
		t.Fatalf("目录应 3：%d", exit)
	}
	_, _, exit = runCLIWith(p, "check", "-")
	if exit != core.ExitInvalidInput {
		t.Fatal("'-' 应 3")
	}
	_, _, exit = runCLIWith(p, "check")
	if exit != core.ExitUsage {
		t.Fatal("缺参应 2")
	}
	_, _, exit = runCLIWith(p, "check", bad, "extra")
	if exit != core.ExitUsage {
		t.Fatal("多余参数应 2")
	}

	good := filepath.Join(dir, "ok.json")
	if _, _, code := runCLIWith(syntheticProbe(), "snapshot", "--scope", "path", good); code != 0 {
		t.Fatal(code)
	}
	looks := 0
	p = syntheticProbe()
	p.LookPath = func(name string) (string, error) {
		looks++
		return "", os.ErrNotExist
	}
	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		t.Fatal("工具表失败不得探测")
		return core.VersionProbeResult{}
	}
	_, _, exit = runCLIWith(p, "check", "--scope", "tools", "--tools-file", missingTools, good)
	if exit != core.ExitNotFound || looks != 0 {
		t.Fatalf("工具表失败应在采集前返回：exit=%d looks=%d", exit, looks)
	}
}

func TestCheckOSArchIgnoreMetadataAndDryRun(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	p := syntheticProbe()
	if _, _, exit := runCLIWith(p, "snapshot", "--scope", "env", base); exit != 0 {
		t.Fatal(exit)
	}
	p.Hostname = func() string { return "other-host" }
	p.Now = func() time.Time { return time.Date(2030, 1, 2, 3, 4, 5, 0, time.UTC) }
	before := mustRead(t, base)
	jout, _, exit := runCLIWith(p, "--json", "--dry-run", "check", "--scope", "env", base)
	if exit != 0 {
		t.Fatalf("hostname 与时间不是漂移：%d %s", exit, jout)
	}
	rep := decodeCheck(t, jout, true)
	if rep.CapturedAt != "2030-01-02T03:04:05Z" {
		t.Fatalf("报告时间应是本次采集：%s", rep.CapturedAt)
	}
	if !bytes.Equal(mustRead(t, base), before) {
		t.Fatal("dry-run 不得改基线")
	}

	p.GOOS = "windows"
	jout, _, exit = runCLIWith(p, "--json", "check", "--scope", "env", base)
	if exit != 1 {
		t.Fatalf("os 必须参与：%d %s", exit, jout)
	}
	rep = decodeCheck(t, jout, false)
	if !rep.Diff.OSChanged {
		t.Fatal("os_changed")
	}
}

func TestCheckCaptureOnce(t *testing.T) {
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	if _, _, exit := runCLIWith(syntheticProbe(), "snapshot", "--scope", "tools", base); exit != 0 {
		t.Fatal(exit)
	}
	var looks []string
	p := syntheticProbe()
	p.LookPath = func(name string) (string, error) {
		looks = append(looks, name)
		if name == "git" {
			return "/synth/bin/git", nil
		}
		return "", os.ErrNotExist
	}
	if _, _, exit := runCLIWith(p, "check", "--scope", "tools", base); exit != 0 {
		t.Fatal(exit)
	}
	if len(looks) != len(core.ToolCatalog) {
		t.Fatalf("应恰好采集一次：%v", looks)
	}
}

func windowsProbe(path string) core.Probe {
	p := syntheticProbe()
	p.GOOS = "windows"
	p.PathListSep = ';'
	p.LookupEnv = func(name string) (string, bool) {
		if name == "PATH" {
			return path, true
		}
		return "", false
	}
	p.LookPath = func(name string) (string, error) { return "", os.ErrNotExist }
	return p
}

func envOnlyDoc(entry core.EnvEntry) *core.Document {
	env := make([]core.EnvEntry, len(core.EnvCatalog))
	for i, name := range core.EnvCatalog {
		env[i] = core.EnvEntry{Name: name}
		if name == entry.Name {
			env[i] = entry
		}
	}
	return &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{}, Tools: []core.ToolEntry{}, Env: env,
	}
}

func writeSnap(t *testing.T, path string, doc *core.Document) {
	t.Helper()
	// 直接构造 check 夹具，允许同一用例改动基线内容。
	raw, err := json.Marshal(doc)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, raw, 0600); err != nil {
		t.Fatal(err)
	}
}

func bombProbe(t *testing.T) core.Probe {
	t.Helper()
	p := syntheticProbe()
	p.LookupEnv = func(name string) (string, bool) {
		t.Fatalf("坏基线不得采集：%s", name)
		return "", false
	}
	p.LookPath = func(name string) (string, error) {
		t.Fatalf("坏基线不得 LookPath：%s", name)
		return "", os.ErrNotExist
	}
	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		t.Fatalf("坏基线不得探测：%s", path)
		return core.VersionProbeResult{}
	}
	p.Now = func() time.Time {
		t.Fatal("坏基线不得采集时钟")
		return time.Time{}
	}
	p.Hostname = func() string {
		t.Fatal("坏基线不得采集主机名")
		return ""
	}
	return p
}

func mustRead(t *testing.T, path string) []byte {
	t.Helper()
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

func decodeEnvelope(t *testing.T, raw string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(raw), &env); err != nil {
		t.Fatal(err)
	}
	return env
}

func decodeCheck(t *testing.T, raw string, ok bool) core.CheckReport {
	t.Helper()
	env := decodeEnvelope(t, raw)
	if env.OK != ok || env.Command != "check" || env.Version != "0.13.0" || env.Result == nil {
		t.Fatalf("envelope=%+v", env)
	}
	buf, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var rep core.CheckReport
	if err := json.Unmarshal(buf, &rep); err != nil {
		t.Fatal(err)
	}
	return rep
}
