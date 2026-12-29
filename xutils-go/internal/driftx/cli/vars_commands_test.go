package cli

import (
	"encoding/json"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func varsValueProbe(current bool) core.Probe {
	p := syntheticProbe()
	base := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) {
		switch name {
		case "CustomChanged":
			if current {
				return "synthetic-right-changed", true
			}
			return "synthetic-left-changed", true
		case "CustomGone":
			if !current {
				return "synthetic-left-gone", true
			}
			return "", false
		case "CustomAdded":
			if current {
				return "合成新增-é", true
			}
			return "", false
		case "CustomEmpty":
			return "", true
		case "CustomUnicode":
			return "合成値-𝄞", true
		case "CustomUnset":
			return "", false
		default:
			return base(name)
		}
	}
	return p
}

func varsExpectedChanges() []core.FieldChange {
	return []core.FieldChange{
		{Name: "CustomChanged", Change: core.ChangeChanged, Left: strCLI("synthetic-left-changed"), Right: strCLI("synthetic-right-changed")},
		{Name: "CustomGone", Change: core.ChangeOnlyLeft, Left: strCLI("synthetic-left-gone")},
		{Name: "CustomAdded", Change: core.ChangeOnlyRight, Right: strCLI("合成新增-é")},
	}
}

func varsAssertNoRawValues(t *testing.T, text string) {
	t.Helper()
	for _, value := range []string{"synthetic-left-changed", "synthetic-right-changed", "synthetic-left-gone", "合成新增-é", "合成値-𝄞", "/synth/home"} {
		if strings.Contains(text, value) {
			t.Fatalf("non-verbose human output leaked synthetic raw value %q: %q", value, text)
		}
	}
}

func TestVarsCommandsHumanJSONQuietVerboseSameModel(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	vars := filepath.Join(dir, "vars.txt")
	left, right := filepath.Join(dir, "left.json"), filepath.Join(dir, "right.json")
	varsWriteFixture(t, vars, []byte("HOME\nCustomChanged\nCustomGone\nCustomAdded\nCustomEmpty\nCustomUnicode\nCustomUnset\nCustomChanged\n"))
	for _, fixture := range []struct {
		path    string
		current bool
	}{{left, false}, {right, true}} {
		out, errb, exit := runCLIWith(varsValueProbe(fixture.current), "snapshot", "--env-values", "--scope", "env", "--vars-file", vars, fixture.path)
		if exit != 0 {
			t.Fatalf("fixture snapshot exit=%d stdout=%q stderr=%q", exit, out, errb)
		}
	}
	before, names := mustRead(t, left), varsDirectoryNames(t, dir)
	preview := filepath.Join(dir, "new.json")
	modes := []struct {
		name    string
		flags   []string
		json    bool
		quiet   bool
		verbose bool
	}{
		{"human", nil, false, false, false},
		{"JSON", []string{"--json"}, true, false, false},
		{"quiet", []string{"-q"}, false, true, false},
		{"verbose", []string{"-v"}, false, false, true},
		{"quiet wins verbose", []string{"-q", "-v"}, false, true, false},
		{"JSON wins verbose", []string{"--json", "-v"}, true, false, false},
		{"JSON wins quiet", []string{"--json", "-q"}, true, false, false},
	}
	for _, command := range []string{"snapshot", "diff", "check"} {
		for _, mode := range modes {
			t.Run(command+"/"+mode.name, func(t *testing.T) {
				args := append(slices.Clone(mode.flags), command, "--scope", "env", "--vars-file", vars)
				wantExit := 1
				switch command {
				case "snapshot":
					args = append(args, "--env-values", "--dry-run", preview)
					wantExit = 0
				case "diff":
					args = append(args, left, right)
				case "check":
					args = append(args, "--dry-run", left)
				}
				out, errb, exit := runCLIWith(varsValueProbe(true), args...)
				if exit != wantExit {
					t.Fatalf("exit=%d stdout=%q stderr=%q", exit, out, errb)
				}
				if mode.json {
					env := decodeEnvelope(t, out)
					if env.Command != command || env.Version != "0.13.0" || env.OK != (wantExit == 0) || env.Result == nil {
						t.Fatalf("envelope=%+v", env)
					}
					if wantExit == 1 && (env.Error == nil || env.Error.Code != core.CodeNotIdentical) {
						t.Fatalf("difference must retain result and not_identical: %+v", env)
					}
					switch command {
					case "snapshot":
						rep := varsDecodeSnapshot(t, out)
						if rep.Written || !rep.DryRun || rep.EnvTotal != 22 || rep.EnvSet != 6 || rep.File != preview || rep.Snapshot.Schema != "driftx.snapshot.v1" || !slices.Equal(rep.Scope, []string{"env"}) {
							t.Fatalf("snapshot=%+v", rep)
						}
					case "diff", "check":
						var rep *core.DiffReport
						if command == "check" {
							check := decodeCheck(t, out, false)
							if check.Baseline != left || check.CapturedAt != "2026-10-29T12:00:00Z" || check.ProbeVersion {
								t.Fatalf("check=%+v", check)
							}
							rep = check.Diff
						} else {
							raw, err := json.Marshal(env.Result)
							if err != nil {
								t.Fatal(err)
							}
							rep = &core.DiffReport{}
							if err := json.Unmarshal(raw, rep); err != nil {
								t.Fatal(err)
							}
						}
						if rep == nil || rep.Identical || !reflect.DeepEqual(rep.Env, varsExpectedChanges()) || len(rep.Tools) != 0 || !rep.Path.Equal || !slices.Equal(rep.Scope, []string{"env"}) {
							t.Fatalf("diff=%+v", rep)
						}
					}
				} else {
					var want string
					if command == "snapshot" {
						want = "file     " + preview + "\nwritten  false\nos       linux\npath     0\ntools    0/0 found\nenv      6/22 set\n"
						if mode.quiet {
							want = preview + "\n"
						}
					} else if mode.quiet {
						want = "env CustomChanged\nenv CustomGone\nenv CustomAdded\n"
					} else {
						if command == "check" {
							want = "baseline   " + left + "\ncurrent    current\n"
						} else {
							want = "left       " + left + "\nright      " + right + "\n"
						}
						want += "identical  false\nenv:\n  CustomChanged  changed\n  CustomGone  only_left\n  CustomAdded  only_right\n"
					}
					if out != want {
						t.Fatalf("human output=%q want=%q", out, want)
					}
					varsAssertNoRawValues(t, out)
				}
				if mode.verbose {
					if command == "snapshot" {
						if !strings.Contains(errb, "captured_at=2026-10-29T12:00:00Z hostname=driftx-fixture") {
							t.Fatalf("snapshot verbose metadata missing: %q", errb)
						}
					} else {
						for _, value := range []string{"synthetic-left-changed", "synthetic-right-changed", "synthetic-left-gone", "合成新增-é"} {
							if !strings.Contains(errb, value) {
								t.Fatalf("verbose stderr missing value %q: %q", value, errb)
							}
						}
					}
				} else if errb != "" {
					t.Fatalf("JSON/quiet/default must not emit verbose or raw values to stderr: %q", errb)
				}
				varsAssertUnchanged(t, dir, left, before, names)
			})
		}
	}
}

func TestCheckVarsCaptureOnceAndNeverInfersBaselineNames(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base, vars := filepath.Join(dir, "env.json"), filepath.Join(dir, "vars.txt")
	varsWriteFixture(t, vars, []byte("HOME\nCustom\nCustom\n"))
	p := syntheticProbe()
	lookup := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) {
		if name == "Custom" {
			return "synthetic-custom", true
		}
		return lookup(name)
	}
	if out, errb, exit := runCLIWith(p, "snapshot", "--env-values", "--scope", "env", "--vars-file", vars, base); exit != 0 {
		t.Fatalf("fixture exit=%d stdout=%q stderr=%q", exit, out, errb)
	}
	doc, e := core.ReadDocument(base)
	if e != nil {
		t.Fatal(e)
	}
	doc.Env = append(doc.Env, core.EnvEntry{Name: "BaselineOnlyNeverLookup", Set: true, Value: strCLI("synthetic-baseline-only")})
	writeSnap(t, base, doc)
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, explicit := range []bool{false, true} {
		for _, dryRun := range []bool{false, true} {
			tracked, calls := varsTrackedProbe()
			baseLookup := tracked.LookupEnv
			tracked.LookupEnv = func(name string) (string, bool) {
				v, ok := baseLookup(name)
				if name == "BaselineOnlyNeverLookup" || (!explicit && name == "Custom") {
					t.Fatalf("check inferred a lookup from baseline: %s", name)
				}
				if name == "Custom" {
					return "synthetic-custom", true
				}
				return v, ok
			}
			args := []string{"--json", "check", "--scope", "env", base}
			if explicit {
				args = append([]string{"--vars-file", vars}, args...)
			}
			if dryRun {
				args = append([]string{"--dry-run"}, args...)
			}
			out, _, exit := runCLIWith(tracked, args...)
			if exit != 1 {
				t.Fatalf("baseline-only set name must be only_left: exit=%d %s", exit, out)
			}
			wantLookup := varsCLIFrozenNames()
			wantDiff := []core.FieldChange{{Name: "BaselineOnlyNeverLookup", Change: core.ChangeOnlyLeft, Left: strCLI("synthetic-baseline-only")}}
			if explicit {
				wantLookup = append(wantLookup, "Custom")
			} else {
				wantDiff = append([]core.FieldChange{{Name: "Custom", Change: core.ChangeOnlyLeft, Left: strCLI("synthetic-custom")}}, wantDiff...)
			}
			if calls.now != 1 || calls.hostname != 1 || calls.version != 0 || len(calls.lookPath) != 0 || !slices.Equal(calls.lookup, wantLookup) {
				t.Fatalf("check must capture exactly once, only explicit names: %+v want=%q", calls, wantLookup)
			}
			rep := decodeCheck(t, out, false)
			if rep.Diff.Right != "current" || !reflect.DeepEqual(rep.Diff.Env, wantDiff) {
				t.Fatalf("diff=%+v want=%+v", rep.Diff, wantDiff)
			}
			varsAssertUnchanged(t, dir, base, before, names)
		}
	}
}

func TestVarsHelpExamples10And11Contract(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	help, _, exit := runCLIWith(bombProbe(t), "--help")
	for _, action := range []string{"snapshot", "check"} {
		actionHelp, _, _ := runCLIWith(bombProbe(t), action, "--help")
		help += actionHelp
	}
	if exit != 0 {
		t.Fatal(exit)
	}
	for _, example := range []string{
		"driftx snapshot --scope env --vars-file vars.txt env.json",
		"driftx check --scope env --vars-file vars.txt env.json",
	} {
		if !strings.Contains(help, example) {
			t.Errorf("help missing exact example: %s", example)
		}
	}
	dir := t.TempDir()
	t.Chdir(dir)
	vars, base := filepath.Join(dir, "vars.txt"), filepath.Join(dir, "env.json")
	varsWriteFixture(t, vars, []byte("# explicit synthetic name\nCustom\n"))
	p := syntheticProbe()
	lookup := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) {
		if name == "Custom" {
			return "synthetic-example-value", true
		}
		return lookup(name)
	}
	t.Run("example10_snapshot_scope_env_vars_file", func(t *testing.T) {
		t.Chdir(t.TempDir())
		varsWriteFixture(t, "vars.txt", mustRead(t, vars))
		args := []string{"snapshot", "--scope", "env", "--vars-file", "vars.txt", "env.json"}
		out, errb, exit := runCLIWith(p, args...)
		if exit != 0 || errb != "" || !strings.Contains(out, "file     env.json") || !strings.Contains(out, "env      3/17 set") {
			t.Fatalf("example10 human exit=%d stdout=%q stderr=%q", exit, out, errb)
		}
		doc, e := core.ReadDocument("env.json")
		if e != nil || len(doc.Env) != 0 || len(doc.EnvStates) != 17 || doc.EnvStates[16].Name != "Custom" || doc.EnvStates[16].State != "nonempty" || len(doc.Path) != 0 || len(doc.Tools) != 0 {
			t.Fatalf("example10 document=%+v error=%v", doc, e)
		}
		args[len(args)-1] = "second.json"
		out, _, exit = runCLIWith(p, append([]string{"--json"}, args...)...)
		if exit != 0 {
			t.Fatalf("example10 JSON exit=%d output=%s", exit, out)
		}
		rep := varsDecodeSnapshot(t, out)
		if !rep.Written || rep.EnvTotal != 17 || rep.EnvSet != 3 || rep.File != "second.json" {
			t.Fatalf("example10 JSON=%+v", rep)
		}
	})
	t.Run("example11_check_scope_env_vars_file", func(t *testing.T) {
		if _, _, exit := runCLIWith(p, "snapshot", "--scope", "env", "--vars-file", "vars.txt", "env.json"); exit != 0 {
			t.Fatal(exit)
		}
		before, names := mustRead(t, base), varsDirectoryNames(t, dir)
		args := []string{"check", "--scope", "env", "--vars-file", "vars.txt", "env.json"}
		out, errb, exit := runCLIWith(p, args...)
		if exit != 0 || errb != "" || out != "baseline   env.json\ncurrent    current\nenv        仅比较状态，未比较原值\nidentical  true\n" {
			t.Fatalf("example11 human exit=%d stdout=%q stderr=%q", exit, out, errb)
		}
		out, _, exit = runCLIWith(p, append([]string{"--json"}, args...)...)
		if exit != 0 {
			t.Fatalf("example11 JSON exit=%d output=%s", exit, out)
		}
		rep := decodeCheck(t, out, true)
		if rep.Baseline != "env.json" || !rep.Diff.Identical || rep.Diff.Right != "current" || !slices.Equal(rep.Scope, []string{"env"}) {
			t.Fatalf("example11 JSON=%+v", rep)
		}
		varsAssertUnchanged(t, dir, base, before, names)
	})
}
