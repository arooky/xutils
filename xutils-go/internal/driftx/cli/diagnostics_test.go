package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func readNotes(t *testing.T, out string) *core.Diagnostics {
	t.Helper()
	var obj struct {
		Result struct{ Diagnostics *core.Diagnostics }
	}
	if err := json.Unmarshal([]byte(out), &obj); err != nil || obj.Result.Diagnostics == nil || obj.Result.Diagnostics.Notes == nil {
		t.Fatalf("诊断缺失 %v %s", err, out)
	}
	return obj.Result.Diagnostics
}

func expectNote(t *testing.T, d *core.Diagnostics, side, scope, name, code string) {
	t.Helper()
	for _, n := range d.Notes {
		if n.Side == side && n.Scope == scope && n.Name == name && n.Code == code && n.Message != "" {
			return
		}
	}
	t.Fatalf("缺少 %s %s %s %s，实际 %+v", side, scope, name, code, d.Notes)
}

func TestDiagnosticsLookupAndNoImplicitSpawn(t *testing.T) {
	p := syntheticProbe()
	p.LookPath = func(name string) (string, error) {
		switch name {
		case "git":
			return "/fake/git", nil
		case "go":
			return "./go", fmt.Errorf("策略限制: %w", exec.ErrDot)
		case "node":
			return "", os.ErrPermission
		case "cmake":
			return "", errors.New("不得泄漏的路径")
		default:
			return "", exec.ErrNotFound
		}
	}
	p.VersionOf = func(string, []string, time.Duration) core.VersionProbeResult {
		t.Fatal("未授权版本探测")
		return core.VersionProbeResult{}
	}
	out, stderr, code := runCLIWith(p, "snapshot", "--scope", "tools", "--dry-run", "--diagnostics", "--json", "sample.json")
	if code != 0 || stderr != "" || strings.Contains(out, "不得泄漏") {
		t.Fatal(code, stderr, out)
	}
	d := readNotes(t, out)
	for name, reason := range map[string]string{"git": "version_skipped", "go": "lookup_restricted", "node": "lookup_restricted", "cmake": "lookup_failed", "python": "lookup_miss"} {
		expectNote(t, d, "current", "tools", name, reason)
	}
	expectNote(t, d, "current", "env", "", "not_collected")
	plain, stderr, code := runCLIWith(p, "snapshot", "--scope", "tools", "--dry-run", "sample.json")
	if code != 0 || !strings.Contains(stderr, "工具位置未知") || strings.Contains(plain, "工具位置未知") {
		t.Fatal(code, plain, stderr)
	}
	_, stderr, code = runCLIWith(p, "snapshot", "--scope", "tools", "--dry-run", "--diagnostics", "-q", "sample.json")
	if code != 0 || stderr != "" {
		t.Fatal(code, stderr)
	}
}

func TestDiagnosticsProbeFailures(t *testing.T) {
	for reason, result := range map[string]core.VersionProbeResult{
		"version_nonzero":      {NonZero: true, Line: "不可采用"},
		"version_timeout":      {TimedOut: true},
		"version_start_failed": {StartErr: "不得泄漏的路径"},
		"version_empty":        {},
	} {
		t.Run(reason, func(t *testing.T) {
			p := syntheticProbe()
			p.VersionOf = func(string, []string, time.Duration) core.VersionProbeResult { return result }
			out, stderr, code := runCLIWith(p, "snapshot", "--scope", "tools", "--dry-run", "--diagnostics", "--json", "--probe-version", "sample.json")
			if code != 0 || stderr != "" || strings.Contains(out, "不得泄漏") || strings.Contains(out, "不可采用") {
				t.Fatal(code, stderr, out)
			}
			expectNote(t, readNotes(t, out), "current", "tools", "git", reason)
		})
	}
}

func TestDiagnosticsNeverInferOrExpandV1(t *testing.T) {
	dir := t.TempDir()
	base, other := filepath.Join(dir, "基线.json"), filepath.Join(dir, "另一份.json")
	p := syntheticProbe()
	if _, _, code := runCLIWith(p, "snapshot", "--scope", "path", base); code != 0 {
		t.Fatal(code)
	}
	doc, err := core.ReadDocument(base)
	if err != nil {
		t.Fatal(err)
	}
	secret := "不得泄漏的变量原值"
	doc.Env = append(doc.Env, core.EnvEntry{Name: "BASE_ONLY", Set: true, Value: &secret})
	doc.Tools = append(doc.Tools, core.ToolEntry{Name: "baseline-only", Found: true, Path: &secret}, core.ToolEntry{Name: "git"})
	if e := core.WriteDocument(other, doc); e != nil {
		t.Fatal(e)
	}
	before := mustRead(t, other)
	lookup, which := p.LookupEnv, p.LookPath
	p.LookupEnv = func(n string) (string, bool) {
		if n == "BASE_ONLY" {
			t.Fatal("按基线扩大变量范围")
		}
		return lookup(n)
	}
	p.LookPath = func(n string) (string, error) {
		if n == "baseline-only" {
			t.Fatal("按基线扩大工具范围")
		}
		return which(n)
	}
	p.VersionOf = func(string, []string, time.Duration) core.VersionProbeResult {
		t.Fatal("不应查询版本")
		return core.VersionProbeResult{}
	}
	out, stderr, code := runCLIWith(p, "check", "--diagnostics", "--json", other)
	if code != 1 || stderr != "" || !bytes.Equal(before, mustRead(t, other)) {
		t.Fatal(code, stderr)
	}
	d := readNotes(t, out)
	raw, _ := json.Marshal(d)
	if bytes.Contains(raw, []byte(secret)) {
		t.Fatal("诊断泄漏")
	}
	expectNote(t, d, "baseline", "snapshot", "", "conditions_unknown")
	expectNote(t, d, "current", "env", "BASE_ONLY", "not_collected")
	expectNote(t, d, "current", "tools", "baseline-only", "not_collected")
	expectNote(t, d, "baseline", "tools", "git", "lookup_unknown")
	expectNote(t, d, "baseline", "tools", "baseline-only", "version_unknown")
	expectNote(t, d, "baseline", "env", "HOME", "entry_unknown")
	out, stderr, code = runCLIWith(bombProbe(t), "diff", "--diagnostics", "--json", base, other)
	if code != 1 || stderr != "" {
		t.Fatal(code, stderr)
	}
	d = readNotes(t, out)
	expectNote(t, d, "left", "tools", "", "empty_unknown")
	expectNote(t, d, "left", "env", "BASE_ONLY", "entry_unknown")
	for _, n := range d.Notes {
		if n.Code == "not_collected" {
			t.Fatal("猜测历史范围")
		}
	}
	_, stderr, code = runCLIWith(bombProbe(t), "diff", "--diagnostics", base, base)
	if code != 0 || !strings.Contains(stderr, "不能确认是否采集") {
		t.Fatal(code, stderr)
	}
	_, _, code = runCLIWith(bombProbe(t), "check", "--diagnostics", "--probe-version", filepath.Join(dir, "缺失.json"))
	if code != 4 {
		t.Fatal(code)
	}
}

func TestNativePathBinaryCompatibility(t *testing.T) {
	h := newAcceptance(t)
	raw := "/tmp/one ::/tmp/two"
	native := []string{"/tmp/one ", "", "/tmp/two"}
	legacy := []string{"/tmp/one", "/tmp/two"}
	if runtime.GOOS == "windows" {
		raw = "\"C:\\one;two\";;C:\\Three"
		native = []string{"C:\\one;two", "", "C:\\Three"}
		legacy = []string{"\"C:\\one", "two\"", "C:\\Three"}
	}
	h.env[0] = "PATH=" + raw
	for _, action := range []string{"snapshot", "check", "diff"} {
		help := h.run(0, action, "-h").out
		if !strings.Contains(help, "--native-path") || !strings.Contains(help, "--diagnostics") {
			t.Fatal(help)
		}
	}
	old := h.run(0, "snapshot", "--scope", "path", "--json", "old.json")
	if strings.Contains(old.out, "diagnostics") {
		t.Fatal(old.out)
	}
	plan := h.run(0, "snapshot", "--scope", "path", "--diagnostics", "--json", "--dry-run", "planned.json")
	expectNote(t, readNotes(t, plan.out), "current", "path", "", "legacy_path_loss")
	fresh := h.run(0, "snapshot", "--scope", "path", "--native-path", "--diagnostics", "--json", "env.json")
	if !readNotes(t, fresh.out).NativePath {
		t.Fatal(fresh.out)
	}
	for file, want := range map[string][]string{"old.json": legacy, "env.json": native} {
		data := mustRead(t, filepath.Join(h.dir, file))
		var doc core.Document
		if json.Unmarshal(data, &doc) != nil || !slices.Equal(doc.Path, want) || doc.Schema != core.SnapshotSchema || bytes.Contains(data, []byte("diagnostics")) {
			t.Fatalf("磁盘文档 %s", data)
		}
	}
	check := h.run(0, "check", "--scope", "path", "--native-path", "--diagnostics", "--json", "env.json")
	expectNote(t, readNotes(t, check.out), "baseline", "snapshot", "", "conditions_unknown")
	h.run(1, "diff", "--scope", "path", "--native-path", "env.json", "old.json")
	if runtime.GOOS != "windows" {
		h.env[0] = "PATH=/tmp/one::/tmp/two"
		h.run(1, "check", "--scope", "path", "--native-path", "env.json")
		h.run(0, "snapshot", "--scope", "path", "--native-path", "space.json")
		h.run(0, "diff", "--scope", "path", "env.json", "space.json")
		h.run(1, "diff", "--scope", "path", "--native-path", "env.json", "space.json")
	}
}

func TestDiagnosticPathState(t *testing.T) {
	for _, tc := range []struct {
		set  bool
		code string
	}{{false, "path_unset"}, {true, "path_empty"}} {
		p := syntheticProbe()
		p.LookupEnv = func(n string) (string, bool) {
			if n != "PATH" {
				t.Fatalf("额外变量 %s", n)
			}
			return "", tc.set
		}
		out, stderr, code := runCLIWith(p, "snapshot", "--dry-run", "--diagnostics", "--native-path", "--scope", "path", "--json", "test.json")
		if code != 0 || stderr != "" {
			t.Fatal(code, stderr)
		}
		expectNote(t, readNotes(t, out), "current", "path", "", tc.code)
	}
}
