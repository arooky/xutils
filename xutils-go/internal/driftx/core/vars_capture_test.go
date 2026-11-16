package core

import (
	"encoding/json"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"
	"time"
)

// 独立写死预期，避免冻结目录被修改后测试仍同源通过。
func varsFrozenNames() []string {
	return []string{"PATHEXT", "HOME", "USERPROFILE", "GOPATH", "GOROOT", "JAVA_HOME", "PYTHONHOME", "PYTHONPATH", "NODE_PATH", "DOTNET_ROOT", "TEMP", "TMP", "SHELL", "COMSPEC", "USER", "USERNAME"}
}

func TestCaptureExtraVarsFrozenFirstExactDedupAndValues(t *testing.T) {
	if !slices.Equal(EnvCatalog, varsFrozenNames()) {
		t.Fatalf("frozen env catalog changed: %q", EnvCatalog)
	}
	for _, pathScope := range []bool{false, true} {
		t.Run(map[bool]string{false: "env", true: "path_env"}[pathScope], func(t *testing.T) {
			p := testProbe()
			base := p.LookupEnv
			var looked []string
			now, host := 0, 0
			p.Now = func() time.Time { now++; return time.Date(2026, 11, 16, 1, 2, 3, 0, time.UTC) }
			p.Hostname = func() string { host++; return "vars-fixture" }
			p.LookupEnv = func(name string) (string, bool) {
				looked = append(looked, name)
				switch name {
				case "CustomEmpty":
					return "", true
				case "CustomUnicode":
					return "合成値-é-𝄞", true
				case "CustomUnset":
					return "ignored-when-unset", false
				case "home":
					return "/synth/lower-home", true
				default:
					return base(name)
				}
			}
			p.LookPath = func(name string) (string, error) {
				t.Fatalf("env capture must not LookPath: %s", name)
				return "", nil
			}
			p.VersionOf = func(string, []string, time.Duration) VersionProbeResult {
				t.Fatal("env capture must not spawn")
				return VersionProbeResult{}
			}
			extra := []string{"HOME", "CustomEmpty", "CustomUnset", "CustomUnicode", "CustomEmpty", "home", "HOME", "CustomUnicode"}
			before := slices.Clone(extra)
			doc, warnings := CaptureEx(p, CaptureConfig{Scope: Scope{Path: pathScope, Env: true}, ExtraVars: extra})
			wantNames := append(varsFrozenNames(), "CustomEmpty", "CustomUnset", "CustomUnicode", "home")
			wantLookup := slices.Clone(wantNames)
			if pathScope {
				wantLookup = append([]string{"PATH"}, wantLookup...)
			}
			if !slices.Equal(looked, wantLookup) || now != 1 || host != 1 {
				t.Fatalf("lookup=%q want=%q Now=%d Hostname=%d", looked, wantLookup, now, host)
			}
			if !slices.Equal(envNames(doc.Env), wantNames) || len(warnings) != 0 || len(doc.Tools) != 0 {
				t.Fatalf("env=%q warnings=%q tools=%d", envNames(doc.Env), warnings, len(doc.Tools))
			}
			if !slices.Equal(extra, before) {
				t.Fatal("CaptureEx mutated caller's extra names")
			}
			entries := indexEnv(doc.Env)
			if e := entries["CustomEmpty"]; !e.Set || e.Value == nil || *e.Value != "" {
				t.Fatalf("set empty must retain nonnil pointer: %+v", e)
			}
			if e := entries["CustomUnset"]; e.Set || e.Value != nil {
				t.Fatalf("unset must discard returned string: %+v", e)
			}
			if e := entries["CustomUnicode"]; !e.Set || e.Value == nil || *e.Value != "合成値-é-𝄞" {
				t.Fatalf("Unicode value not preserved: %+v", e)
			}
			if pathScope && !slices.Equal(doc.Path, []string{`C:\Windows`, `C:/Windows`, `D:\Tools`}) {
				t.Fatalf("vars must not change PATH splitting: %q", doc.Path)
			}
			file := filepath.Join(t.TempDir(), "snapshot.json")
			if e := WriteDocument(file, doc); e != nil {
				t.Fatal(e)
			}
			loaded, e := ReadDocument(file)
			if e != nil || !reflect.DeepEqual(loaded, doc) {
				t.Fatalf("extra vars roundtrip mismatch: error=%v", e)
			}
		})
	}
}

func TestCaptureWindowsLookupCaseInsensitiveButNameIdentityExact(t *testing.T) {
	p := testProbe()
	var looked []string
	values := map[string]string{"HOME": `C:\synth\home`, "CUSTOM": "合成-case-value"}
	p.LookupEnv = func(name string) (string, bool) {
		looked = append(looked, name)
		value, ok := values[strings.ToUpper(name)]
		return value, ok
	}
	doc, _ := CaptureEx(p, CaptureConfig{Scope: Scope{Env: true}, ExtraVars: []string{"home", "HOME", "Custom", "custom", "Custom", "home"}})
	want := append(varsFrozenNames(), "home", "Custom", "custom")
	if !slices.Equal(looked, want) || !slices.Equal(envNames(doc.Env), want) {
		t.Fatalf("Windows must preserve distinct key spellings: lookup=%q env=%q", looked, envNames(doc.Env))
	}
	for _, names := range [][]string{{"HOME", "home"}, {"Custom", "custom"}} {
		entries := indexEnv(doc.Env)
		upper, lower := entries[names[0]], entries[names[1]]
		if !upper.Set || !lower.Set || upper.Value == nil || lower.Value == nil || *upper.Value != *lower.Value {
			t.Fatalf("case-insensitive fake lookup should return same values: %+v %+v", upper, lower)
		}
		left, right := baseDoc(), baseDoc()
		left.Env, right.Env = []EnvEntry{upper}, []EnvEntry{lower}
		rep := DiffDocumentsWithScope("left", "right", left, right, Scope{Env: true})
		if rep.Identical || len(rep.Env) != 2 || rep.Env[0].Name != names[0] || rep.Env[1].Name != names[1] || rep.Env[0].Change != ChangeOnlyLeft || rep.Env[1].Change != ChangeOnlyRight {
			t.Fatalf("Windows diff must not fold variable keys: %+v", rep.Env)
		}
	}
}

func TestCaptureExtraVarsSkippedWhenEnvScopeOff(t *testing.T) {
	p := testProbe()
	var looked []string
	base := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) { looked = append(looked, name); return base(name) }
	doc, _ := CaptureEx(p, CaptureConfig{Scope: Scope{Path: true}, ExtraVars: []string{"HOME", "Custom", "custom"}})
	if !slices.Equal(looked, []string{"PATH"}) || len(doc.Env) != 0 || len(doc.Tools) != 0 {
		t.Fatalf("unselected vars must not be looked up: lookup=%q env=%+v", looked, doc.Env)
	}
}

func TestExtraVarsDiffOrderedUnionFrozenThenLeftThenRight(t *testing.T) {
	left, right := baseDoc(), baseDoc()
	left.Env, right.Env = []EnvEntry{}, []EnvEntry{}
	// 倒序输入冻结项，避免错误的文档顺序实现碰巧通过。
	frozen := varsFrozenNames()
	for i := len(frozen) - 1; i >= 0; i-- {
		left.Env = append(left.Env, EnvEntry{Name: frozen[i], Set: true, Value: strp("synth-left-" + frozen[i])})
		right.Env = append(right.Env, EnvEntry{Name: frozen[i], Set: true, Value: strp("synth-right-" + frozen[i])})
	}
	left.Env = append(left.Env,
		EnvEntry{Name: "Zulu", Set: true, Value: strp("synth-z-old")},
		EnvEntry{Name: "home", Set: true, Value: strp("synth-home")},
		EnvEntry{Name: "Custom", Set: true, Value: strp("synth-custom")},
		EnvEntry{Name: "Gone", Set: true, Value: strp("synth-gone")},
		EnvEntry{Name: "Empty", Set: true, Value: strp("")},
		EnvEntry{Name: "Missing", Set: false},
	)
	right.Env = append(right.Env,
		EnvEntry{Name: "RightZulu", Set: true, Value: strp("synth-added-z")},
		EnvEntry{Name: "custom", Set: true, Value: strp("synth-custom")},
		EnvEntry{Name: "Added", Set: true, Value: strp("合成新增")},
		EnvEntry{Name: "Zulu", Set: true, Value: strp("synth-z-new")},
		EnvEntry{Name: "Empty", Set: false},
		EnvEntry{Name: "Missing", Set: false},
	)
	wantUnion := append(varsFrozenNames(), "Zulu", "home", "Custom", "Gone", "Empty", "Missing", "RightZulu", "custom", "Added")
	if got := orderedUnion(envNames(left.Env), envNames(right.Env), EnvCatalog); !slices.Equal(got, wantUnion) {
		t.Fatalf("ordered union=%q want=%q", got, wantUnion)
	}
	beforeLeft, _ := json.Marshal(left)
	beforeRight, _ := json.Marshal(right)
	rep := DiffDocumentsWithScope("left", "right", left, right, Scope{Env: true})
	want := make([]FieldChange, 0, len(wantUnion)-1)
	for _, name := range varsFrozenNames() {
		want = append(want, FieldChange{Name: name, Change: ChangeChanged, Left: strp("synth-left-" + name), Right: strp("synth-right-" + name)})
	}
	want = append(want,
		FieldChange{Name: "Zulu", Change: ChangeChanged, Left: strp("synth-z-old"), Right: strp("synth-z-new")},
		FieldChange{Name: "home", Change: ChangeOnlyLeft, Left: strp("synth-home")},
		FieldChange{Name: "Custom", Change: ChangeOnlyLeft, Left: strp("synth-custom")},
		FieldChange{Name: "Gone", Change: ChangeOnlyLeft, Left: strp("synth-gone")},
		FieldChange{Name: "Empty", Change: ChangeOnlyLeft, Left: strp("")},
		FieldChange{Name: "RightZulu", Change: ChangeOnlyRight, Right: strp("synth-added-z")},
		FieldChange{Name: "custom", Change: ChangeOnlyRight, Right: strp("synth-custom")},
		FieldChange{Name: "Added", Change: ChangeOnlyRight, Right: strp("合成新增")},
	)
	if rep.Identical || !reflect.DeepEqual(rep.Env, want) {
		t.Fatalf("env diff=%+v want=%+v", rep.Env, want)
	}
	afterLeft, _ := json.Marshal(left)
	afterRight, _ := json.Marshal(right)
	if string(beforeLeft) != string(afterLeft) || string(beforeRight) != string(afterRight) {
		t.Fatal("diff modified input documents")
	}
}
