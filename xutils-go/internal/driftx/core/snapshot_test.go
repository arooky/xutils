package core

import (
	"errors"
	"strings"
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
	if doc.Tools[0].Version != nil {
		t.Fatalf("缺省不探测：version=%v", doc.Tools[0].Version)
	}
	if doc.Tools[1].Found || doc.Tools[1].Path != nil || doc.Tools[1].Version != nil {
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
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		t.Fatalf("scope 不含 tools 时不得 spawn：%s %v", path, args)
		return VersionProbeResult{}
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

func TestCaptureWithoutProbeVersionDoesNotSpawn(t *testing.T) {
	p := testProbe()
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		t.Fatalf("未 --probe-version 不得 spawn：%s %v", path, args)
		return VersionProbeResult{}
	}
	doc, warns := CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}})
	if len(warns) != 0 {
		t.Fatalf("warnings=%v", warns)
	}
	if !doc.Tools[0].Found || doc.Tools[0].Version != nil {
		t.Fatalf("git %+v", doc.Tools[0])
	}
}

func TestCaptureProbeVersionOnlyFound(t *testing.T) {
	p := testProbe()
	var called []string
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		called = append(called, path+" "+strings.Join(args, " "))
		if path != `C:\Program Files\Git\cmd\git.exe` {
			t.Fatalf("应使用 LookPath 路径：%s", path)
		}
		if len(args) != 1 || args[0] != "--version" {
			t.Fatalf("git 旗标：%v", args)
		}
		return VersionProbeResult{Line: "git version fixture"}
	}
	doc, warns := CaptureEx(p, CaptureConfig{Scope: AllScope(), ProbeVersion: true})
	if len(called) != 1 {
		t.Fatalf("只应对 found 工具 spawn：%v", called)
	}
	if len(warns) != 0 {
		t.Fatalf("warnings=%v", warns)
	}
	if deref(doc.Tools[0].Version) != "git version fixture" {
		t.Fatalf("git version：%+v", doc.Tools[0])
	}
	if doc.Tools[1].Found || doc.Tools[1].Version != nil {
		t.Fatalf("未找到须 version=null：%+v", doc.Tools[1])
	}
}

func TestCaptureProbeVersionGoFlag(t *testing.T) {
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		if name == "go" {
			return `/usr/local/go/bin/go`, nil
		}
		return "", errors.New("not found")
	}
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		if path != `/usr/local/go/bin/go` || len(args) != 1 || args[0] != "version" {
			t.Fatalf("go 应 spawn path+version：%s %v", path, args)
		}
		return VersionProbeResult{Line: "go version go1.24.0 windows/amd64"}
	}
	doc, _ := CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}, ProbeVersion: true})
	if deref(doc.Tools[1].Version) != "go version go1.24.0 windows/amd64" {
		t.Fatalf("go %+v", doc.Tools[1])
	}
}

func TestCaptureProbeVersionTimeoutAndNonZero(t *testing.T) {
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		switch name {
		case "git":
			return `C:\hang\git.exe`, nil
		case "go":
			return `C:\fail\go.exe`, nil
		default:
			return "", errors.New("not found")
		}
	}
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		if strings.Contains(path, "hang") {
			return VersionProbeResult{TimedOut: true, Line: "should-ignore"}
		}
		return VersionProbeResult{NonZero: true, Line: "should-ignore"}
	}
	doc, warns := CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}, ProbeVersion: true})
	if doc.Tools[0].Version != nil || doc.Tools[1].Version != nil {
		t.Fatalf("失败须 null：git=%v go=%v", doc.Tools[0].Version, doc.Tools[1].Version)
	}
	if len(warns) != 2 {
		t.Fatalf("warnings=%v", warns)
	}
	if !strings.Contains(warns[0], "超时") || !strings.Contains(warns[1], "退出码非零") {
		t.Fatalf("warnings=%v", warns)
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

func TestCaptureExtraToolsAppendAndDedup(t *testing.T) {
	p := testProbe()
	var looked []string
	base := p.LookPath
	p.LookPath = func(name string) (string, error) {
		looked = append(looked, name)
		if name == "rustc" {
			return `/usr/bin/rustc`, nil
		}
		return base(name)
	}
	doc, _ := CaptureEx(p, CaptureConfig{
		Scope:      Scope{Tools: true},
		ExtraTools: []string{"git", "rustc", "git"},
	})
	if len(doc.Tools) != len(ToolCatalog)+1 {
		t.Fatalf("tools=%d", len(doc.Tools))
	}
	last := doc.Tools[len(doc.Tools)-1]
	if last.Name != "rustc" || !last.Found || deref(last.Path) != `/usr/bin/rustc` || last.Version != nil {
		t.Fatalf("extra %+v", last)
	}
	gitCount := 0
	for _, n := range looked {
		if n == "git" {
			gitCount++
		}
	}
	if gitCount != 1 {
		t.Fatalf("git 应去重后只 LookPath 一次：%v", looked)
	}
}

func TestCaptureExtraToolsProbeVersion(t *testing.T) {
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		if name == "rustc" {
			return `/usr/bin/rustc`, nil
		}
		return "", errors.New("not found")
	}
	var spawned []string
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		spawned = append(spawned, path+" "+strings.Join(args, " "))
		return VersionProbeResult{Line: "rustc 1.80"}
	}
	doc, _ := CaptureEx(p, CaptureConfig{
		Scope:        Scope{Tools: true},
		ProbeVersion: true,
		ExtraTools:   []string{"rustc"},
	})
	if len(spawned) != 1 || spawned[0] != `/usr/bin/rustc --version` {
		t.Fatalf("spawn=%v", spawned)
	}
	last := doc.Tools[len(doc.Tools)-1]
	if last.Name != "rustc" || deref(last.Version) != "rustc 1.80" {
		t.Fatalf("%+v", last)
	}
}
