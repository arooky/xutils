package cli

import (
	"encoding/json"
	"os"
	"reflect"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestEnvStateSnapshot(t *testing.T) {
	t.Chdir(t.TempDir())
	if err := os.WriteFile("vars.txt", []byte("CustomChanged\nCustomEmpty\nCustomUnset\nCustomChanged\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	args := []string{"--env-state-only", "snapshot", "--scope", "env", "--vars-file", "vars.txt", "--json", "--diagnostics", "states.json"}
	out, stderr, code := runCLIWith(varsValueProbe(false), append(args, "--dry-run")...)
	if code != 0 || stderr != "" {
		t.Fatal(code, stderr, out)
	}
	varsAssertNoRawValues(t, out)
	if _, err := os.Stat("states.json"); !os.IsNotExist(err) {
		t.Fatalf("预览写入了文件：%v", err)
	}
	out, stderr, code = runCLIWith(varsValueProbe(false), args...)
	if code != 0 || stderr != "" {
		t.Fatal(code, stderr, out)
	}
	raw, err := os.ReadFile("states.json")
	if err != nil {
		t.Fatal(err)
	}
	varsAssertNoRawValues(t, string(raw)+out)
	var disk map[string]any
	var envelope struct {
		Result struct {
			Snapshot map[string]any
			Set      int `json:"env_set"`
			Total    int `json:"env_total"`
		}
	}
	if json.Unmarshal(raw, &disk) != nil || json.Unmarshal([]byte(out), &envelope) != nil ||
		envelope.Result.Set != 4 || envelope.Result.Total != 19 {
		t.Fatal(out)
	}
	for _, doc := range []map[string]any{disk, envelope.Result.Snapshot} {
		if doc["schema"] != "driftx.snapshot.v2" || len(doc["env"].([]any)) != 0 ||
			len(doc["path"].([]any)) != 0 || len(doc["tools"].([]any)) != 0 || doc["hostname"] != "driftx-fixture" {
			t.Fatal(doc)
		}
		entries := doc["env_states"].([]any)
		if len(entries) != 19 {
			t.Fatal(entries)
		}
		for i, state := range []string{"nonempty", "empty", "unset"} {
			e := entries[16+i].(map[string]any)
			if len(e) != 2 || e["state"] != state || e["name"] != []string{"CustomChanged", "CustomEmpty", "CustomUnset"}[i] {
				t.Fatal(e)
			}
		}
	}
}

func TestEnvStateCompare(t *testing.T) {
	t.Chdir(t.TempDir())
	if err := os.WriteFile("vars", []byte("CustomChanged\nCustomGone\nCustomAdded\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"old", "new", "private"} {
		args := []string{"snapshot", "--scope", "env", "--vars-file", "vars", name}
		if name != "private" {
			args = append(args, "--env-values")
		}
		if out, stderr, code := runCLIWith(varsValueProbe(name != "old"), args...); code != 0 {
			t.Fatal(code, stderr, out)
		}
	}
	for _, args := range [][]string{
		{"diff", "old", "private"}, {"diff", "private", "old"}, {"diff", "--env-state-only", "old", "new"},
		{"check", "--env-state-only", "--vars-file", "vars", "old"},
	} {
		args = append(args, "--scope", "env", "--diagnostics")
		for _, mode := range []string{"--json", "-v", "-q"} {
			out, stderr, code := runCLIWith(varsValueProbe(true), append(args, mode)...)
			varsAssertNoRawValues(t, out+stderr)
			if code != 1 || strings.Contains(out, "CustomChanged") || !strings.Contains(out, "CustomGone") || !strings.Contains(out, "CustomAdded") {
				t.Fatalf("%v %s %d %s %s", args, mode, code, out, stderr)
			}
			if mode == "--json" && (stderr != "" || !strings.Contains(out, "state_only") || !strings.Contains(out, "nonempty") || !strings.Contains(out, "unset")) {
				t.Fatal(out, stderr)
			}
		}
	}
	for _, args := range [][]string{{"diff", "new", "private"}, {"check", "--vars-file", "vars", "private"}} {
		out, stderr, code := runCLIWith(varsValueProbe(true), append(args, "--scope", "env")...)
		if code != 0 || stderr != "" || !strings.Contains(out, "未比较原值") {
			t.Fatal(code, stderr, out)
		}
	}
	out, stderr, code := runCLIWith(varsValueProbe(true), "check", "--json", "private")
	varsAssertNoRawValues(t, out+stderr)
	if code != 1 || !strings.Contains(out, "scope_mismatch") || !strings.Contains(out, "scope_gaps") || !strings.Contains(out, "only_left") {
		t.Fatal(code, stderr, out)
	}
}

func TestEnvStateInvalid(t *testing.T) {
	t.Chdir(t.TempDir())
	for _, action := range []string{"snapshot", "diff", "check"} {
		out, stderr, code := runCLIWith(bombProbe(t), action, "--scope", "path", "--env-state-only", "--json", "missing")
		if code != 2 || !strings.Contains(out, "usage_error") || !strings.Contains(stderr, "env") {
			t.Fatal(code, stderr, out)
		}
	}
	if _, errb, code := runCLIWith(syntheticProbe(), "snapshot", "--scope", "env", "--env-state-only", "valid"); code != 0 {
		t.Fatal(code, errb)
	}
	raw, err := os.ReadFile("valid")
	if err != nil {
		t.Fatal(err)
	}
	for _, edit := range [][2]string{
		{"nonempty", "unknown"}, {"nonempty", "synthetic-left-gone"},
		{"\"env\": []", "\"env\": [{\"value\":\"synthetic-left-gone\"}]"},
		{"\"name\": \"HOME\"", "\"name\": \"HOME\", \"value\":\"synthetic-left-gone\""},
		{"\"name\": \"HOME\"", "\"name\": \"GOPATH\""},
		{"\"env_states\"", "\"missing\""}, {"\"capture_scope\"", "\"missing\""},
	} {
		bad := strings.Replace(string(raw), edit[0], edit[1], 1)
		if bad == string(raw) {
			t.Fatal("测试未生成反例", edit)
		}
		if err := os.WriteFile("bad", []byte(bad), 0o600); err != nil {
			t.Fatal(err)
		}
		out, stderr, code := runCLIWith(bombProbe(t), "check", "--json", "--vars-file", "missing", "bad")
		varsAssertNoRawValues(t, out+stderr)
		if code != 3 || !strings.Contains(out, "invalid_snapshot") {
			t.Fatal(code, stderr, out)
		}
	}
}

func TestEnvStateScopeAndSelection(t *testing.T) {
	t.Chdir(t.TempDir())
	p := syntheticProbe()
	if err := os.WriteFile("vars", []byte("CustomUnset\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	for _, args := range [][]string{
		{"snapshot", "--scope", "env", "--env-state-only", "private"},
		{"snapshot", "--env-values", "--scope", "env", "--vars-file", "vars", "legacy"},
		{"snapshot", "--env-state-only", "all"},
	} {
		out, stderr, code := runCLIWith(p, args...)
		if code != 0 || stderr != "" {
			t.Fatal(code, stderr, out)
		}
	}
	all, e := core.ReadDocument("all")
	if e != nil || len(all.Path) != 2 || len(all.Tools) != 10 || len(all.Env) != 0 || len(all.EnvStates) != 16 {
		t.Fatal(e, all)
	}
	for _, tc := range []struct {
		left, right    string
		code           int
		mismatch, gaps []string
	}{
		{"private", "private", 0, nil, []string{"path", "tools"}},
		{"legacy", "private", 1, nil, []string{"path", "tools"}},
		{"private", "all", 1, []string{"path", "tools"}, []string{"path", "tools"}},
	} {
		out, stderr, code := runCLIWith(bombProbe(t), "diff", "--json", "--diagnostics", tc.left, tc.right)
		varsAssertNoRawValues(t, out+stderr)
		var env struct{ Result *core.DiffReport }
		if code != tc.code || stderr != "" || json.Unmarshal([]byte(out), &env) != nil || env.Result == nil {
			t.Fatal(code, stderr, out)
		}
		r := env.Result
		if r.Identical != (code == 0) || !reflect.DeepEqual(r.ScopeGaps, tc.gaps) || !reflect.DeepEqual(r.ScopeMismatch, tc.mismatch) || r.EnvComparison != "state_only" {
			t.Fatal(out)
		}
		if tc.left == "legacy" {
			if len(r.Env) != 1 || r.Env[0].Name != "CustomUnset" || r.Env[0].Change != "only_left" || r.Env[0].Left == nil || *r.Env[0].Left != "unset" || r.Env[0].Right != nil {
				t.Fatal(out)
			}
			expectNote(t, r.Diagnostics, "right", "env", "CustomUnset", "entry_unknown")
		}
	}
}

func TestEnvStateLegacyInvalid(t *testing.T) {
	t.Chdir(t.TempDir())
	bad := "{\"schema\":\"driftx.snapshot.v1\",\"path\":[],\"tools\":[],\"env\":[{\"name\":\"HOME\",\"set\":true,\"value\":null}]}"
	if err := os.WriteFile("bad", []byte(bad), 0o600); err != nil {
		t.Fatal(err)
	}
	out, stderr, code := runCLIWith(bombProbe(t), "check", "--env-state-only", "--json", "bad")
	if code != 3 || !strings.Contains(out, "invalid_snapshot") || stderr != "" {
		t.Fatal(code, stderr, out)
	}
}

func TestEnvStateBinary(t *testing.T) {
	h := newAcceptance(t)
	h.run(0, "snapshot", "--scope", "env", "--env-state-only", "states.json")
	h.env = append(h.env, "HOME=synthetic-hidden-new")
	got := h.run(0, "check", "--scope", "env", "states.json")
	if !strings.Contains(got.out, "未比较原值") {
		t.Fatal(got)
	}
	h.env = append(h.env, "HOME=")
	changed := h.run(1, "check", "--scope", "env", "--json", "states.json")
	if !strings.Contains(changed.out, `"left": "nonempty"`) || !strings.Contains(changed.out, `"right": "empty"`) || strings.Contains(changed.out, "synthetic-") {
		t.Fatal(changed)
	}
}
