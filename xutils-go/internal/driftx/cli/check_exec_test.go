package cli

import (
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

const touchStubSrc = `package main

import (
	"fmt"
	"os"
)

func main() {
	exe, err := os.Executable()
	if err != nil {
		os.Exit(1)
	}
	if err := os.WriteFile(exe+".ran", []byte("ran"), 0o644); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
	if len(os.Args) > 1 && (os.Args[1] == "--version" || os.Args[1] == "version") {
		fmt.Println("stub-version")
	}
}
`

func TestCheckDoesNotExecuteBaselinePath(t *testing.T) {
	restore := core.SetVersionCommandEnv(cleanCheckChildEnv)
	t.Cleanup(restore)

	dir := t.TempDir()
	built := buildTouchStub(t, dir)
	hist := filepath.Join(dir, exeName("historical"))
	resolved := filepath.Join(dir, exeName("resolved"))
	copyExe(t, built, hist)
	copyExe(t, built, resolved)

	path := hist
	tools := make([]core.ToolEntry, len(core.ToolCatalog))
	for i, name := range core.ToolCatalog {
		tools[i] = core.ToolEntry{Name: name}
		if name == "git" {
			tools[i].Found = true
			tools[i].Path = &path
		}
	}
	base := filepath.Join(dir, "base.json")
	writeSnap(t, base, &core.Document{
		Schema: core.SnapshotSchema, CapturedAt: "2020-01-01T00:00:00Z",
		OS: "linux", Arch: "amd64", Hostname: "old", PathSep: ":",
		Path: []string{}, Tools: tools, Env: []core.EnvEntry{},
	})

	probe := syntheticProbe()
	probe.LookPath = func(name string) (string, error) {
		if name == "git" {
			return resolved, nil
		}
		return "", os.ErrNotExist
	}
	probe.VersionOf = core.ProbeToolVersion

	if _, _, exit := runCLIWith(probe, "check", "--scope", "tools", base); exit != core.ExitDiffer && exit != core.ExitOK {
		t.Fatalf("exit=%d", exit)
	}
	if fileExists(hist+".ran") || fileExists(resolved+".ran") {
		t.Fatal("未开启探测时不得执行基线路径或当前路径")
	}

	if _, _, exit := runCLIWith(probe, "check", "--scope", "tools", "--probe-version", base); exit != core.ExitDiffer && exit != core.ExitOK {
		t.Fatalf("probe exit=%d", exit)
	}
	if fileExists(hist + ".ran") {
		t.Fatal("不得执行基线里记录的路径")
	}
	if !fileExists(resolved + ".ran") {
		t.Fatal("开启探测后应只执行本次解析出的路径")
	}
}

func cleanCheckChildEnv() []string {
	env := []string{"DRIFTX_FIXTURE=1"}
	if runtime.GOOS == "windows" {
		env = append(env, `PATH=C:\driftx-empty-stub`, "PATHEXT=.EXE")
		for _, key := range []string{"SYSTEMROOT", "WINDIR", "SYSTEMDRIVE"} {
			if v := os.Getenv(key); v != "" {
				env = append(env, key+"="+v)
			}
		}
		return env
	}
	return append(env, "PATH=/driftx-empty-stub")
}

func buildTouchStub(t *testing.T, dir string) string {
	t.Helper()
	src := filepath.Join(dir, "stubsrc")
	if err := os.Mkdir(src, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(src, "main.go"), []byte(touchStubSrc), 0o644); err != nil {
		t.Fatal(err)
	}
	cmd := exec.Command("go", "mod", "init", "example.com/driftxstub")
	cmd.Dir = src
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go mod init: %v\n%s", err, out)
	}
	outPath := filepath.Join(dir, exeName("stub"))
	cmd = exec.Command("go", "build", "-o", outPath, ".")
	cmd.Dir = src
	if b, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build stub: %v\n%s", err, b)
	}
	return outPath
}

func copyExe(t *testing.T, src, dst string) {
	t.Helper()
	raw, err := os.ReadFile(src)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(dst, raw, 0o755); err != nil {
		t.Fatal(err)
	}
}

func exeName(name string) string {
	if runtime.GOOS == "windows" {
		return name + ".exe"
	}
	return name
}

func fileExists(path string) bool {
	_, err := os.Stat(path)
	return err == nil
}
