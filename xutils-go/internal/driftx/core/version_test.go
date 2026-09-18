package core

import (
	"errors"
	"os/exec"
	"path/filepath"
	"runtime"
	"testing"
	"time"
)

func TestVersionArgsFrozen(t *testing.T) {
	if got := VersionArgs("go"); len(got) != 1 || got[0] != "version" {
		t.Fatalf("go → version，得到 %v", got)
	}
	if got := VersionArgs("git"); len(got) != 1 || got[0] != "--version" {
		t.Fatalf("git → --version，得到 %v", got)
	}
	if got := VersionArgs("pwsh"); len(got) != 1 || got[0] != "--version" {
		t.Fatalf("pwsh → --version，得到 %v", got)
	}
}

func TestFirstVersionLineStdoutThenStderr(t *testing.T) {
	if got := FirstVersionLine([]byte("git version 2.0\nmore"), []byte("stderr")); got != "git version 2.0" {
		t.Fatalf("%q", got)
	}
	if got := FirstVersionLine([]byte("\n  \n"), []byte("Python 3.12.0\r\n")); got != "Python 3.12.0" {
		t.Fatalf("stderr 首行：%q", got)
	}
	if got := FirstVersionLine(nil, nil); got != "" {
		t.Fatalf("空：%q", got)
	}
}

func buildVerprobe(t *testing.T) string {
	t.Helper()
	out := filepath.Join(t.TempDir(), "verprobe")
	if runtime.GOOS == "windows" {
		out += ".exe"
	}
	cmd := exec.Command("go", "build", "-o", out, ".")
	cmd.Dir = filepath.Join("testdata", "verprobe")
	if b, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("build verprobe: %v\n%s", err, b)
	}
	return out
}

func TestProbeToolVersionFixtureIO(t *testing.T) {
	bin := buildVerprobe(t)

	ok := ProbeToolVersion(bin, []string{"--version"}, time.Second)
	if ok.TimedOut || ok.NonZero || ok.StartErr != "" || ok.Line != "fixture 1.2.3" {
		t.Fatalf("ok: %+v", ok)
	}

	goFlag := ProbeToolVersion(bin, []string{"version"}, time.Second)
	if goFlag.Line != "fixture 1.2.3" {
		t.Fatalf("go version 旗标：%+v", goFlag)
	}

	stderr := ProbeToolVersion(bin, []string{"-stderr"}, time.Second)
	if stderr.Line != "stderr-version 9.9.9" {
		t.Fatalf("stderr 首行：%+v", stderr)
	}

	fail := ProbeToolVersion(bin, []string{"-fail"}, time.Second)
	if !fail.NonZero || fail.Line != "" {
		t.Fatalf("非零：%+v", fail)
	}

	empty := ProbeToolVersion(bin, []string{"-empty"}, time.Second)
	if empty.Line != "" || empty.NonZero || empty.TimedOut {
		t.Fatalf("空输出：%+v", empty)
	}

	start := time.Now()
	hang := ProbeToolVersion(bin, []string{"-hang"}, 80*time.Millisecond)
	elapsed := time.Since(start)
	if !hang.TimedOut {
		t.Fatalf("应超时：%+v", hang)
	}
	if elapsed > 2*time.Second {
		t.Fatalf("超时过长：%s", elapsed)
	}
}

func TestCaptureProbeVersionRealSpawn(t *testing.T) {
	bin := buildVerprobe(t)
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		if name == "git" {
			return bin, nil
		}
		return "", errors.New("not found")
	}
	p.VersionOf = ProbeToolVersion
	p.VersionTimeout = time.Second
	doc, warns := CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}, ProbeVersion: true})
	if len(warns) != 0 {
		t.Fatalf("warnings=%v", warns)
	}
	if deref(doc.Tools[0].Version) != "fixture 1.2.3" {
		t.Fatalf("git %+v", doc.Tools[0])
	}
}
