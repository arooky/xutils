package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func varsCLIFrozenNames() []string {
	return []string{"PATHEXT", "HOME", "USERPROFILE", "GOPATH", "GOROOT", "JAVA_HOME", "PYTHONHOME", "PYTHONPATH", "NODE_PATH", "DOTNET_ROOT", "TEMP", "TMP", "SHELL", "COMSPEC", "USER", "USERNAME"}
}

type varsProbeCalls struct {
	now, hostname, version int
	lookup, lookPath       []string
}

func varsTrackedProbe() (core.Probe, *varsProbeCalls) {
	p := syntheticProbe()
	calls := &varsProbeCalls{}
	lookup, lookPath, now, host, version := p.LookupEnv, p.LookPath, p.Now, p.Hostname, p.VersionOf
	p.LookupEnv = func(name string) (string, bool) { calls.lookup = append(calls.lookup, name); return lookup(name) }
	p.LookPath = func(name string) (string, error) {
		calls.lookPath = append(calls.lookPath, name)
		return lookPath(name)
	}
	p.Now = func() time.Time { calls.now++; return now() }
	p.Hostname = func() string { calls.hostname++; return host() }
	p.VersionOf = func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
		calls.version++
		return version(path, args, timeout)
	}
	return p, calls
}

func assertVarsNoCapture(t *testing.T, calls *varsProbeCalls) {
	t.Helper()
	if calls.now != 0 || calls.hostname != 0 || calls.version != 0 || len(calls.lookup) != 0 || len(calls.lookPath) != 0 {
		t.Fatalf("must reject before any capture: %+v", calls)
	}
}

func varsWriteFixture(t *testing.T, path string, raw []byte) {
	t.Helper()
	if err := os.WriteFile(path, raw, 0o600); err != nil {
		t.Fatal(err)
	}
}

func varsDirectoryNames(t *testing.T, dir string) []string {
	t.Helper()
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	names := make([]string, 0, len(entries))
	for _, entry := range entries {
		names = append(names, entry.Name())
	}
	return names
}

func varsAssertUnchanged(t *testing.T, dir, path string, before []byte, names []string) {
	t.Helper()
	if !bytes.Equal(mustRead(t, path), before) || !slices.Equal(varsDirectoryNames(t, dir), names) {
		t.Fatal("operation changed baseline bytes or directory listing (including temp files)")
	}
}

func varsDecodeSnapshot(t *testing.T, raw string) core.SnapshotReport {
	t.Helper()
	env := decodeEnvelope(t, raw)
	if !env.OK || env.Tool != "driftx" || env.Version != "0.13.0" || env.Command != "snapshot" || env.Result == nil || env.Error != nil {
		t.Fatalf("snapshot envelope=%+v", env)
	}
	buf, err := json.Marshal(env.Result)
	if err != nil {
		t.Fatal(err)
	}
	var report core.SnapshotReport
	if err := json.Unmarshal(buf, &report); err != nil {
		t.Fatal(err)
	}
	return report
}

func TestVarsFileFlagChangedAndLastValue(t *testing.T) {
	for _, tc := range []struct {
		name string
		args []string
		set  bool
		path string
	}{
		{"absent", []string{"snapshot", "env.json"}, false, ""},
		{"empty equals", []string{"snapshot", "--vars-file=", "env.json"}, true, ""},
		{"empty separate", []string{"snapshot", "--vars-file", "", "env.json"}, true, ""},
		{"before verb", []string{"--vars-file", "vars.txt", "check", "env.json"}, true, "vars.txt"},
		{"after verb", []string{"check", "--vars-file=vars.txt", "env.json"}, true, "vars.txt"},
		{"last wins", []string{"snapshot", "--vars-file=first.txt", "--vars-file=last.txt", "env.json"}, true, "last.txt"},
		{"last empty stays explicit", []string{"snapshot", "--vars-file=first.txt", "--vars-file=", "env.json"}, true, ""},
	} {
		t.Run(tc.name, func(t *testing.T) {
			var stdout, stderr bytes.Buffer
			opts, _, _, _, handled := parse(tc.args, &stdout, &stderr)
			if handled || opts.VarsFile != tc.path || opts.VarsFileSet != tc.set {
				t.Fatalf("VarsFile=%q VarsFileSet=%t handled=%t stdout=%q stderr=%q", opts.VarsFile, opts.VarsFileSet, handled, stdout.String(), stderr.String())
			}
		})
	}
}

func TestVarsFileMissingFlagValueIsUsageBeforeCapture(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	for _, command := range []string{"snapshot", "check", "diff"} {
		p, calls := varsTrackedProbe()
		out, _, exit := runCLIWith(p, "--json", command, "--vars-file")
		env := decodeEnvelope(t, out)
		if exit != core.ExitUsage || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUsageError {
			t.Fatalf("%s exit=%d envelope=%+v", command, exit, env)
		}
		assertVarsNoCapture(t, calls)
	}
}

func TestVarsFileInvalidBeforeCaptureEvenWithoutEnvScope(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base := filepath.Join(dir, "baseline.json")
	doc := core.CaptureWithScope(syntheticProbe(), core.Scope{Path: true})
	writeSnap(t, base, doc)
	badUTF8 := filepath.Join(dir, "utf8.txt")
	badName := filepath.Join(dir, "assignment.txt")
	badPath := filepath.Join(dir, "path-name.txt")
	varsWriteFixture(t, badUTF8, []byte{'#', 0xff})
	varsWriteFixture(t, badName, []byte("Custom=synthetic-invalid\n"))
	varsWriteFixture(t, badPath, []byte("pAtH\n"))
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, tc := range []struct {
		name, path, code string
		exit             int
	}{
		{"empty", "", core.CodeInvalidPath, 3},
		{"whitespace", " \t", core.CodeInvalidPath, 3},
		{"dash", "-", core.CodeInvalidPath, 3},
		{"missing", filepath.Join(dir, "missing.txt"), core.CodeNotFound, 4},
		{"directory", dir, core.CodeNotAFile, 3},
		{"UTF8", badUTF8, core.CodeInvalidPath, 3},
		{"assignment", badName, core.CodeInvalidPath, 3},
		{"PATH variant", badPath, core.CodeInvalidPath, 3},
	} {
		for _, command := range []string{"snapshot", "check"} {
			for _, dryRun := range []bool{false, true} {
				t.Run(fmt.Sprintf("%s/%s/dry=%t", tc.name, command, dryRun), func(t *testing.T) {
					p, calls := varsTrackedProbe()
					args := []string{"--json", command, "--scope", "path", "--probe-version", "--vars-file=" + tc.path, base}
					if dryRun {
						args = append([]string{"--dry-run"}, args...)
					}
					out, _, exit := runCLIWith(p, args...)
					env := decodeEnvelope(t, out)
					if exit != tc.exit || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != tc.code {
						t.Fatalf("exit=%d envelope=%+v want=%s/%d", exit, env, tc.code, tc.exit)
					}
					assertVarsNoCapture(t, calls)
					varsAssertUnchanged(t, dir, base, before, names)
				})
			}
		}
	}
}

func TestCheckValidatesBaselineThenToolsThenVars(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	good := filepath.Join(dir, "baseline.json")
	bad := filepath.Join(dir, "bad-baseline.json")
	varsBad := filepath.Join(dir, "bad-vars.txt")
	toolsGood := filepath.Join(dir, "tools.txt")
	toolsMissing := filepath.Join(dir, "missing-tools.txt")
	varsWriteFixture(t, bad, []byte("{"))
	varsWriteFixture(t, varsBad, []byte("Custom=synthetic-only\n"))
	varsWriteFixture(t, toolsGood, []byte("git\n"))
	writeSnap(t, good, core.CaptureWithScope(syntheticProbe(), core.Scope{Env: true}))
	before, names := mustRead(t, good), varsDirectoryNames(t, dir)
	for _, tc := range []struct {
		name, baseline, tools, code, message string
		exit                                 int
	}{
		{"bad baseline first", bad, toolsMissing, core.CodeInvalidSnapshot, "", 3},
		{"missing baseline first", filepath.Join(dir, "missing-baseline.json"), toolsMissing, core.CodeNotFound, "missing-baseline.json", 4},
		{"tools before vars", good, toolsMissing, core.CodeNotFound, "missing-tools.txt", 4},
		{"vars after tools", good, toolsGood, core.CodeInvalidPath, "", 3},
	} {
		t.Run(tc.name, func(t *testing.T) {
			p, calls := varsTrackedProbe()
			out, _, exit := runCLIWith(p, "--json", "--dry-run", "check", "--scope", "tools", "--probe-version", "--tools-file", tc.tools, "--vars-file", varsBad, tc.baseline)
			env := decodeEnvelope(t, out)
			if exit != tc.exit || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != tc.code || (tc.message != "" && !strings.Contains(env.Error.Message, tc.message)) {
				t.Fatalf("exit=%d envelope=%+v", exit, env)
			}
			if tc.baseline == bad && (strings.Contains(env.Error.Message, "missing-tools.txt") || strings.Contains(env.Error.Message, "bad-vars.txt")) {
				t.Fatalf("lower-priority error replaced baseline error: %+v", env.Error)
			}
			assertVarsNoCapture(t, calls)
			varsAssertUnchanged(t, dir, good, before, names)
		})
	}
	out, _, exit := runCLIWith(bombProbe(t), "--json", "check", "--vars-file", dir, bad)
	if exit != 3 || decodeEnvelope(t, out).Error.Code != core.CodeInvalidSnapshot {
		t.Fatalf("baseline must win even over non-regular vars: %d %s", exit, out)
	}
}

func TestDiffCompletelyIgnoresVarsFile(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base := filepath.Join(dir, "old-v1.json")
	varsWriteFixture(t, base, []byte(`{"schema":"driftx.snapshot.v1","captured_at":"2020-01-01T00:00:00Z","os":"linux","arch":"amd64","hostname":"synthetic-old","path_separator":":","path":[],"tools":[{"name":"git","found":false,"path":null}],"env":[{"name":"Custom","set":true,"value":"synthetic-old-value"}]}`))
	bad := filepath.Join(dir, "bad-vars.txt")
	varsWriteFixture(t, bad, []byte{0xff, '=', 0})
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, path := range []string{"", " ", "-", filepath.Join(dir, "missing.txt"), dir, bad} {
		for _, flags := range [][]string{nil, {"--json"}, {"-q"}, {"-v"}, {"--json", "-v", "--dry-run"}} {
			p, calls := varsTrackedProbe()
			args := append(slices.Clone(flags), "diff", "--vars-file="+path, base, base)
			out, errb, exit := runCLIWith(p, args...)
			if exit != 0 {
				t.Fatalf("diff must ignore vars=%q flags=%q: exit=%d stdout=%q stderr=%q", path, flags, exit, out, errb)
			}
			if slices.Contains(flags, "--json") {
				env := decodeEnvelope(t, out)
				if !env.OK || env.Command != "diff" || env.Error != nil {
					t.Fatalf("envelope=%+v", env)
				}
			}
			assertVarsNoCapture(t, calls)
			varsAssertUnchanged(t, dir, base, before, names)
		}
	}
}

func varsPreviewPath(command, base string) string {
	if command == "snapshot" {
		return base + ".preview"
	}
	return base
}

func TestNoVarsAndEmptyVarsHaveIdenticalBytesAndOutput(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	vars := filepath.Join(dir, "vars.txt")
	if _, _, exit := runCLIWith(syntheticProbe(), "snapshot", base); exit != 0 {
		t.Fatal(exit)
	}
	before := mustRead(t, base)
	for _, raw := range [][]byte{nil, []byte("\uFEFF# comment\r\n\n \t\r")} {
		withFile := filepath.Join(t.TempDir(), "with-vars.json")
		varsWriteFixture(t, vars, raw)
		if _, _, exit := runCLIWith(syntheticProbe(), "snapshot", "--vars-file", vars, withFile); exit != 0 {
			t.Fatal(exit)
		}
		if !bytes.Equal(mustRead(t, withFile), before) {
			t.Fatal("empty vars changed default disk bytes")
		}
		for _, flags := range [][]string{nil, {"--json"}, {"-q"}, {"-v"}, {"-q", "-v"}, {"--json", "-v"}} {
			for _, command := range []string{"snapshot", "check", "diff"} {
				args := append(slices.Clone(flags), "--dry-run", command, varsPreviewPath(command, base))
				if command == "diff" {
					args = append(args, base)
				}
				plainOut, plainErr, plainCode := runCLIWith(syntheticProbe(), args...)
				withVars := append([]string{"--vars-file", vars}, args...)
				varsOut, varsErr, varsCode := runCLIWith(syntheticProbe(), withVars...)
				if plainCode != 0 || varsCode != plainCode || varsOut != plainOut || varsErr != plainErr {
					t.Fatalf("empty vars changed %s flags=%q: plain=%d/%q/%q vars=%d/%q/%q", command, flags, plainCode, plainOut, plainErr, varsCode, varsOut, varsErr)
				}
			}
		}
		if !bytes.Equal(mustRead(t, base), before) {
			t.Fatal("dry-run comparison changed existing bytes")
		}
	}
}

func TestValidVarsWithoutEnvScopeNeverLookupExtraNames(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	vars, base := filepath.Join(dir, "vars.txt"), filepath.Join(dir, "env.json")
	varsWriteFixture(t, vars, []byte("\uFEFFHOME\rCustom\r\ncustom\n"))
	writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Path: true}))
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, command := range []string{"snapshot", "check"} {
		p, calls := varsTrackedProbe()
		out, _, exit := runCLIWith(p, "--json", "--dry-run", command, "--scope", "path", "--vars-file", vars, varsPreviewPath(command, base))
		if exit != 0 || !slices.Equal(calls.lookup, []string{"PATH"}) || len(calls.lookPath) != 0 || calls.version != 0 || calls.now != 1 || calls.hostname != 1 {
			t.Fatalf("%s exit=%d capture=%+v output=%s", command, exit, calls, out)
		}
		if command == "snapshot" {
			rep := varsDecodeSnapshot(t, out)
			if rep.EnvTotal != 0 || rep.Snapshot.Env == nil || len(rep.Snapshot.Env) != 0 {
				t.Fatalf("unselected env must stay []: %+v", rep)
			}
		}
		varsAssertUnchanged(t, dir, base, before, names)
	}
}

func TestVarsSnapshotReadonlyTargetPreservesBytesAndCleansTemps(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	vars, base := filepath.Join(dir, "vars.txt"), filepath.Join(dir, "env.json")
	varsWriteFixture(t, vars, []byte("Custom\n"))
	before := []byte("ORIGINAL-SYNTHETIC-BYTES\n")
	varsWriteFixture(t, base, before)
	if err := os.Chmod(base, 0o444); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(base, 0o600) })
	names := varsDirectoryNames(t, dir)
	out, _, exit := runCLIWith(syntheticProbe(), "--json", "snapshot", "--scope", "env", "--vars-file", vars, base)
	env := decodeEnvelope(t, out)
	if exit != 3 || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeSnapshotConflict {
		t.Fatalf("readonly target: exit=%d envelope=%+v", exit, env)
	}
	varsAssertUnchanged(t, dir, base, before, names)
}

func TestVarsSnapshotJSONFrozenOrderAndNullEmptyUnicode(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	vars := filepath.Join(dir, "vars.txt")
	varsWriteFixture(t, vars, []byte("HOME\nCustomEmpty\nCustomUnset\nCustomUnicode\nCustomEmpty\n"))
	p, calls := varsTrackedProbe()
	baseLookup := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) {
		v, ok := baseLookup(name)
		switch name {
		case "CustomEmpty":
			return "", true
		case "CustomUnicode":
			return "合成値-é-𝄞", true
		case "CustomUnset":
			return "synthetic-discard-this", false
		default:
			return v, ok
		}
	}
	out, errb, exit := runCLIWith(p, "--json", "snapshot", "--env-values", "--scope", "env", "--vars-file", vars, filepath.Join(dir, "env.json"))
	if exit != 0 || errb != "" {
		t.Fatalf("exit=%d stdout=%q stderr=%q", exit, out, errb)
	}
	rep := varsDecodeSnapshot(t, out)
	wantNames := append(varsCLIFrozenNames(), "CustomEmpty", "CustomUnset", "CustomUnicode")
	gotNames := make([]string, len(rep.Snapshot.Env))
	for i, entry := range rep.Snapshot.Env {
		gotNames[i] = entry.Name
	}
	if !slices.Equal(gotNames, wantNames) || !slices.Equal(calls.lookup, wantNames) || rep.EnvTotal != 19 || rep.EnvSet != 4 {
		t.Fatalf("names=%q lookup=%q env=%d/%d", gotNames, calls.lookup, rep.EnvSet, rep.EnvTotal)
	}
	want := []core.EnvEntry{
		{Name: "CustomEmpty", Set: true, Value: strCLI("")},
		{Name: "CustomUnset", Set: false},
		{Name: "CustomUnicode", Set: true, Value: strCLI("合成値-é-𝄞")},
	}
	if !reflect.DeepEqual(rep.Snapshot.Env[16:], want) || strings.Contains(out, "synthetic-discard-this") {
		t.Fatalf("extra values=%+v", rep.Snapshot.Env[16:])
	}
	if rep.Snapshot.Schema != "driftx.snapshot.v1" || len(rep.Snapshot.Path) != 0 || len(rep.Snapshot.Tools) != 0 {
		t.Fatalf("schema/scope changed: %+v", rep.Snapshot)
	}
}

func TestExtractCommandOnlyFirstPositionalAndNotFlagValues(t *testing.T) {
	for _, tc := range []struct {
		args []string
		cmd  string
		rest []string
	}{
		{[]string{"bogus", "snapshot"}, "", []string{"bogus", "snapshot"}},
		{[]string{"--json", "bogus", "check"}, "", []string{"--json", "bogus", "check"}},
		{[]string{"snapshot", "check"}, "snapshot", []string{"check"}},
		{[]string{"--vars-file", "check", "snapshot", "out.json"}, "snapshot", []string{"--vars-file", "check", "out.json"}},
		{[]string{"--tools-file", "snapshot", "check", "base.json"}, "check", []string{"--tools-file", "snapshot", "base.json"}},
		{[]string{"--scope", "check", "snapshot", "out.json"}, "snapshot", []string{"--scope", "check", "out.json"}},
		{[]string{"--vars-file=diff", "check", "base.json"}, "check", []string{"--vars-file=diff", "base.json"}},
		{[]string{"--", "snapshot"}, "", []string{"--", "snapshot"}},
	} {
		cmd, rest := extractCommand(tc.args)
		if cmd != tc.cmd || !slices.Equal(rest, tc.rest) {
			t.Fatalf("args=%q cmd=%q rest=%q want=%q/%q", tc.args, cmd, rest, tc.cmd, tc.rest)
		}
	}
}

func TestVarsFileNamedCommandAndUnknownCommandNeverWrites(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	t.Chdir(dir)
	base := filepath.Join(dir, "base.json")
	writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Env: true}))
	for _, name := range []string{"snapshot", "diff", "check"} {
		varsWriteFixture(t, filepath.Join(dir, name), []byte("HOME\n"))
		for _, command := range []string{"snapshot", "check"} {
			for _, before := range []bool{false, true} {
				args := []string{command, "--scope", "env", "--dry-run", varsPreviewPath(command, base)}
				if before {
					args = append([]string{"--vars-file", name}, args...)
				} else {
					args = append(args, "--vars-file", name)
				}
				out, errb, exit := runCLIWith(syntheticProbe(), args...)
				if exit != 0 {
					t.Fatalf("name=%s args=%q exit=%d out=%q err=%q", name, args, exit, out, errb)
				}
			}
		}
	}
	bogus := filepath.Join(dir, "bogus")
	original := []byte("original-synthetic\n")
	varsWriteFixture(t, bogus, original)
	names := varsDirectoryNames(t, dir)
	p, calls := varsTrackedProbe()
	out, _, exit := runCLIWith(p, "--json", "bogus", "snapshot")
	env := decodeEnvelope(t, out)
	if exit != core.ExitUsage || env.Error == nil || env.Error.Code != core.CodeUsageError || env.Result != nil {
		t.Fatalf("unknown command exit=%d envelope=%+v", exit, env)
	}
	assertVarsNoCapture(t, calls)
	varsAssertUnchanged(t, dir, bogus, original, names)
}
