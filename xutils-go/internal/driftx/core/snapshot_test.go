package core

import (
	"errors"
	"testing"
	"time"
)

func testProbe() Probe {
	return Probe{
		LookupEnv: func(name string) (string, bool) {
			switch name {
			case "PATH":
				return `C:\Windows;C:/Windows;D:\Tools`, true
			case "HOME":
				return `C:\Users\dev`, true
			case "JAVA_HOME":
				return "", true // 已设置空值
			default:
				return "", false
			}
		},
		LookPath: func(name string) (string, error) {
			if name == "git" {
				return `C:\Program Files\Git\cmd\git.exe`, nil
			}
			return "", errors.New("not found")
		},
		Now:         func() time.Time { return time.Date(2026, 9, 17, 15, 0, 0, 0, time.UTC) },
		Hostname:    func() string { return "dev-pc" },
		GOOS:        "windows",
		GOARCH:      "amd64",
		PathListSep: ';',
	}
}

func TestCaptureFrozenCatalogAndIO(t *testing.T) {
	doc := Capture(testProbe())
	if doc.Schema != SnapshotSchema {
		t.Fatalf("schema=%s", doc.Schema)
	}
	if doc.CapturedAt != "2026-09-17T15:00:00Z" || doc.Hostname != "dev-pc" {
		t.Fatalf("clock/host 应来自探针：%s %s", doc.CapturedAt, doc.Hostname)
	}
	if len(doc.Path) != 3 || doc.Path[1] != `C:/Windows` {
		t.Fatalf("PATH 应保留原文：%#v", doc.Path)
	}
	if len(doc.Tools) != len(ToolCatalog) || len(doc.Env) != len(EnvCatalog) {
		t.Fatalf("冻结目录长度 tools=%d env=%d", len(doc.Tools), len(doc.Env))
	}
	if !doc.Tools[0].Found || doc.Tools[0].Name != "git" || deref(doc.Tools[0].Path) == "" {
		t.Fatalf("git 应 found：%+v", doc.Tools[0])
	}
	if doc.Tools[1].Found || doc.Tools[1].Path != nil {
		t.Fatalf("go 应 missing：%+v", doc.Tools[1])
	}
	var home, java, pathext *EnvEntry
	for i := range doc.Env {
		e := &doc.Env[i]
		switch e.Name {
		case "HOME":
			home = e
		case "JAVA_HOME":
			java = e
		case "PATHEXT":
			pathext = e
		}
	}
	if home == nil || !home.Set || deref(home.Value) != `C:\Users\dev` {
		t.Fatalf("HOME %+v", home)
	}
	if java == nil || !java.Set || java.Value == nil || *java.Value != "" {
		t.Fatalf("空值仍算 set：%+v", java)
	}
	if pathext == nil || pathext.Set || pathext.Value != nil {
		t.Fatalf("未设置：%+v", pathext)
	}
}

func TestCaptureScopeSkipsLookPath(t *testing.T) {
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		t.Fatalf("scope 不含 tools 时不得 LookPath：%s", name)
		return "", nil
	}
	lookedEnv := map[string]int{}
	base := p.LookupEnv
	p.LookupEnv = func(name string) (string, bool) {
		lookedEnv[name]++
		return base(name)
	}
	doc := CaptureWithScope(p, Scope{Path: true})
	if len(doc.Tools) != 0 || len(doc.Env) != 0 {
		t.Fatalf("应空数组 tools=%d env=%d", len(doc.Tools), len(doc.Env))
	}
	if len(doc.Path) != 3 {
		t.Fatalf("path=%v", doc.Path)
	}
	if lookedEnv["PATH"] == 0 {
		t.Fatal("应读取 PATH")
	}
	if lookedEnv["HOME"] != 0 {
		t.Fatal("scope 不含 env 时不得查冻结变量")
	}
}

func TestCheckUserPath(t *testing.T) {
	if CheckUserPath("") == nil || CheckUserPath("  ") == nil || CheckUserPath("-") == nil {
		t.Fatal("空路径与 - 应 invalid_path")
	}
	if CheckUserPath("env.json") != nil {
		t.Fatal("普通相对路径应通过")
	}
}
