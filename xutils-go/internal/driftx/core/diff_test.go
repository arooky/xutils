package core

import "testing"

func strp(s string) *string { return &s }

func baseDoc() *Document {
	return &Document{
		Schema:     SnapshotSchema,
		CapturedAt: "2026-09-17T15:00:00Z",
		OS:         "windows",
		Arch:       "amd64",
		Hostname:   "a",
		PathSep:    ";",
		Path:       []string{`C:\Windows`, `D:\Tools`},
		Tools: []ToolEntry{
			{Name: "git", Found: true, Path: strp(`C:\Git\git.exe`)},
			{Name: "gcc", Found: false, Path: nil},
		},
		Env: []EnvEntry{
			{Name: "JAVA_HOME", Set: true, Value: strp(`C:\Java\11`)},
			{Name: "HOME", Set: false, Value: nil},
		},
	}
}

func TestDiffIgnoresHostnameAndTime(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.CapturedAt = "2099-01-01T00:00:00Z"
	r.Hostname = "other"
	rep := DiffDocuments("a.json", "b.json", l, r)
	if !rep.Identical {
		t.Fatalf("元数据不应计入差异：%+v", rep)
	}
}

func TestDiffWindowsPathSlashEqual(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.Path = []string{`C:/Windows`, `D:\Tools`}
	rep := DiffDocuments("a.json", "b.json", l, r)
	if !rep.Identical || !rep.Path.Equal {
		t.Fatalf("Windows / 与 \\ 应相同：%+v", rep.Path)
	}
}

func TestDiffPathReorderAndAdd(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.Path = []string{`D:\Tools`, `C:\Windows`}
	rep := DiffDocuments("a.json", "b.json", l, r)
	if rep.Identical || !rep.Path.Reordered || len(rep.Path.Added) != 0 {
		t.Fatalf("应检测重排：%+v", rep.Path)
	}

	r.Path = []string{`C:\Windows`, `E:\New`}
	rep = DiffDocuments("a.json", "b.json", l, r)
	if rep.Path.Reordered || len(rep.Path.Removed) != 1 || len(rep.Path.Added) != 1 {
		t.Fatalf("增删：%+v", rep.Path)
	}
}

func TestDiffToolsAndEnv(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.Tools = []ToolEntry{
		{Name: "git", Found: true, Path: strp(`C:/Git/git.exe`)}, // 同路径
		{Name: "gcc", Found: true, Path: strp(`C:\mingw\gcc.exe`)},
	}
	r.Env = []EnvEntry{
		{Name: "JAVA_HOME", Set: true, Value: strp(`C:\Java\17`)},
		{Name: "HOME", Set: true, Value: strp(`/home/dev`)},
	}
	rep := DiffDocuments("a.json", "b.json", l, r)
	if rep.Identical {
		t.Fatal("应有工具/环境差异")
	}
	if len(rep.Tools) != 1 || rep.Tools[0].Name != "gcc" || rep.Tools[0].Change != ChangeOnlyRight {
		t.Fatalf("gcc only_right：%+v", rep.Tools)
	}
	got := map[string]string{}
	for _, e := range rep.Env {
		got[e.Name] = e.Change
	}
	if got["JAVA_HOME"] != ChangeChanged || got["HOME"] != ChangeOnlyRight {
		t.Fatalf("env：%+v", rep.Env)
	}
}

func TestDiffOSChanged(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.OS = "linux"
	rep := DiffDocuments("a.json", "b.json", l, r)
	if !rep.OSChanged || rep.Identical {
		t.Fatalf("%+v", rep)
	}
}

func TestDiffScopeIgnoresUnselected(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.Env = []EnvEntry{{Name: "JAVA_HOME", Set: true, Value: strp(`C:\Java\99`)}}
	r.Tools = []ToolEntry{{Name: "gcc", Found: true, Path: strp(`C:\mingw\gcc.exe`)}}
	all := DiffDocuments("a.json", "b.json", l, r)
	if all.Identical {
		t.Fatal("全开应有差异")
	}
	rep := DiffDocumentsWithScope("a.json", "b.json", l, r, Scope{Path: true})
	if !rep.Identical || len(rep.Tools) != 0 || len(rep.Env) != 0 {
		t.Fatalf("--scope path 应忽略 tools/env：%+v", rep)
	}
	if len(rep.Scope) != 1 || rep.Scope[0] != ScopePath {
		t.Fatalf("scope=%v", rep.Scope)
	}
	r.Path = []string{`Z:\only`}
	rep = DiffDocumentsWithScope("a.json", "b.json", l, r, Scope{Path: true})
	if rep.Identical || rep.Path.Equal {
		t.Fatal("PATH 差异仍应计入")
	}
}

func TestDiffToolVersionOnly(t *testing.T) {
	l := baseDoc()
	r := baseDoc()
	r.Tools[0].Version = strp("git version 2.45")
	rep := DiffDocuments("a.json", "b.json", l, r)
	if rep.Identical || len(rep.Tools) != 1 || rep.Tools[0].Change != ChangeChanged {
		t.Fatalf("仅 version 不同应 changed：%+v", rep.Tools)
	}
	if deref(rep.Tools[0].Left) != "" || deref(rep.Tools[0].Right) != "git version 2.45" {
		t.Fatalf("left/right 应为版本：%+v", rep.Tools[0])
	}

	r.Tools[0].Version = nil
	rep = DiffDocuments("a.json", "b.json", l, r)
	if !rep.Identical {
		t.Fatalf("双方 version 缺省应相同：%+v", rep.Tools)
	}
}

func TestUnixPathNotFolded(t *testing.T) {
	l := baseDoc()
	l.OS = "linux"
	l.Path = []string{"/Usr/bin"}
	r := baseDoc()
	r.OS = "linux"
	r.Path = []string{"/usr/bin"}
	rep := DiffDocuments("a.json", "b.json", l, r)
	if rep.Path.Equal {
		t.Fatal("Unix 大小写不同应算差异")
	}
}
