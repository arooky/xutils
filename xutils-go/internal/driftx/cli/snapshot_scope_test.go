package cli

import (
	"bytes"
	"os"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestUseSnapshotScopeExactNamesAndNoVersionExecution(t *testing.T) {
	t.Chdir(t.TempDir())
	const raw = `{"schema":"driftx.snapshot.v2","os":"linux","arch":"amd64","path":[],"tools":[
 {"name":"extra","found":false,"path":null},
 {"name":"git","found":true,"path":"/synth/bin/git","version":"unverified-marker"}],
 "env":[],"capture_scope":["tools","env"],"env_states":[
 {"name":"B","state":"nonempty"},{"name":"A","state":"empty"},{"name":"MISSING","state":"unset"}]}`
	if err := os.WriteFile("states.json", []byte(raw), 0600); err != nil {
		t.Fatal(err)
	}
	p := syntheticProbe()
	var calls []string
	p.LookupEnv = func(name string) (string, bool) {
		calls = append(calls, name)
		switch name {
		case "B":
			return "never-print-marker", true
		case "A":
			return "", true
		default:
			return "", false
		}
	}
	p.LookPath = func(name string) (string, error) {
		calls = append(calls, name)
		if name == "git" {
			return "/synth/bin/git", nil
		}
		return "", os.ErrNotExist
	}
	p.VersionOf = func(string, []string, time.Duration) core.VersionProbeResult {
		t.Fatal("不应执行版本探测")
		return core.VersionProbeResult{}
	}
	for _, args := range [][]string{{"--json", "--diagnostics"}, {"-v"}, {"-q"}} {
		calls = nil
		out, stderr, code := runCLIWith(p, append(args, "check", "--use-snapshot-scope", "states.json")...)
		if code != 0 || !slices.Equal(calls, []string{"extra", "git", "B", "A", "MISSING"}) || strings.Contains(out+stderr, "marker") {
			t.Fatal(code, calls, out, stderr)
		}
		switch args[0] {
		case "--json":
			rep := decodeCheck(t, out, true)
			if !rep.UseSnapshotScope || rep.ProbeVersion || rep.ToolsComparison != "location_only" || rep.Diff.EnvComparison != "state_only" ||
				!slices.Equal(rep.Scope, []string{"tools", "env"}) || !rep.Diff.Identical {
				t.Fatal(out)
			}
		case "-v":
			if !strings.Contains(out, "未核验版本") || !strings.Contains(out, "未比较原值") {
				t.Fatal(out)
			}
		case "-q":
			if out+stderr != "" {
				t.Fatal(out, stderr)
			}
		}
	}
	p.LookupEnv = func(name string) (string, bool) {
		if name == "A" {
			return "another-private-marker", true
		}
		return "", false
	}
	out, stderr, code := runCLIWith(p, "--json", "check", "--use-snapshot-scope", "states.json")
	if code != 1 || strings.Contains(out+stderr, "marker") || len(decodeCheck(t, out, false).Diff.Env) != 2 {
		t.Fatal(code, out, stderr)
	}
	if data, err := os.ReadFile("states.json"); err != nil || !bytes.Equal(data, []byte(raw)) {
		t.Fatal("改写了基线", err)
	}
}

func TestUseSnapshotScopeRejectsBeforeProbe(t *testing.T) {
	t.Chdir(t.TempDir())
	for _, args := range [][]string{
		{"snapshot", "file"}, {"diff", "left", "right"}, {"check", "--scope", "env", "file"},
		{"check", "--tools-file=", "file"}, {"check", "--vars-file", "missing", "file"},
		{"check", "--probe-version", "file"}, {"check", "--native-path", "file"}, {"check", "--env-state-only=false", "file"},
	} {
		out, stderr, code := runCLIWith(bombProbe(t), append([]string{"--json", "--use-snapshot-scope"}, args...)...)
		if code != 2 || !strings.Contains(out, "usage_error") || !strings.Contains(stderr, "driftx: 错误：") {
			t.Fatal(args, code, out, stderr)
		}
	}
	for _, bad := range []string{
		`{"schema":"driftx.snapshot.v1","path":[],"tools":[],"env":[]}`,
		`{"schema":"driftx.snapshot.v2","path":[],"tools":[],"env":[],"env":[],"capture_scope":["env"],"env_states":[{"name":"X","state":"empty"}]}`,
		`{"schema":"driftx.snapshot.v2","path":[],"tools":[{"name":"../unsafe","found":false}],"env":[],"capture_scope":["tools","env"],"env_states":[{"name":"X","state":"empty"}]}`,
	} {
		if err := os.WriteFile("bad", []byte(bad), 0600); err != nil {
			t.Fatal(err)
		}
		out, stderr, code := runCLIWith(bombProbe(t), "check", "--use-snapshot-scope", "--json", "bad")
		if code != 3 || stderr != "" || !strings.Contains(out, "invalid_snapshot") {
			t.Fatal(code, out, stderr)
		}
	}
}

func TestUseSnapshotScopePathModeAndEmptyToolList(t *testing.T) {
	t.Chdir(t.TempDir())
	p := syntheticProbe()
	p.LookPath = func(string) (string, error) { t.Fatal("不得补查默认工具"); return "", nil }
	if out, stderr, code := runCLIWith(p, "snapshot", "--scope", "path,env", "--native-path", "--env-state-only", "state"); code != 0 {
		t.Fatal(out, stderr)
	}
	doc, e := core.ReadDocument("state")
	if e != nil || doc.NativePath == nil || !*doc.NativePath {
		t.Fatal(e, doc)
	}
	doc.CaptureScope = core.AllScope().Names()
	for _, legacy := range []bool{false, true} {
		if legacy {
			doc.NativePath = nil
			doc.Path = []string{"/synth/a", "/synth/b"}
		}
		if e := core.WriteDocument("state", doc); e != nil {
			t.Fatal(e)
		}
		out, stderr, code := runCLIWith(p, "check", "--use-snapshot-scope", "--json", "--diagnostics", "state")
		if code != 0 || stderr != "" || strings.Contains(out, "path_mode_unknown") != legacy {
			t.Fatal(code, out, stderr)
		}
		if decodeCheck(t, out, true).Diagnostics.NativePath == legacy {
			t.Fatal(out)
		}
	}
}
