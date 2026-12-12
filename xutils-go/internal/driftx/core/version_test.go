package core

import (
	"context"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"
)

func TestMain(m *testing.M) {
	versionCommandEnv = cleanSubprocessEnv
	os.Exit(m.Run())
}

// cleanSubprocessEnv 只保留启动夹具所需的系统键和合成标记，不继承 HOME 等真实环境。
func cleanSubprocessEnv() []string {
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
	// 先验证新编译的夹具能启动，首次载入与实际的版本探测时限分开。
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	ready := exec.CommandContext(ctx, out, "--version")
	ready.Env = cleanSubprocessEnv()
	if raw, err := ready.CombinedOutput(); err != nil || strings.TrimSpace(string(raw)) != "fixture 1.2.3" {
		t.Fatalf("版本探测夹具未就绪：%v %q", err, raw)
	}
	return out
}

func TestProbeToolVersionFixtureIO(t *testing.T) {
	bin := buildVerprobe(t)

	clean := ProbeToolVersion(bin, []string{"-assert-clean"}, time.Second)
	if clean.Line != "clean" || clean.NonZero || clean.StartErr != "" || clean.TimedOut {
		t.Fatalf("子进程环境应只有白名单：%+v", clean)
	}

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

func TestProbeDoesNotSearchPATH(t *testing.T) {
	dir := t.TempDir()
	bin := buildVerprobe(t)
	placed := filepath.Join(dir, filepath.Base(bin))
	raw, err := os.ReadFile(bin)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(placed, raw, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("PATH", dir)
	marker := filepath.Join(dir, "ran")
	res := ProbeToolVersion(filepath.Base(bin), []string{"-touch", marker}, time.Second)
	if _, err := os.Stat(marker); err == nil {
		t.Fatal("未给出已解析路径时不得再搜索 PATH 执行候选")
	}
	if res.StartErr == "" {
		t.Fatalf("字面文件名应启动失败：%+v", res)
	}
	res = ProbeToolVersion(placed, []string{"-touch", marker}, time.Second)
	if res.StartErr != "" || res.NonZero || res.TimedOut {
		t.Fatalf("已解析路径应执行：%+v", res)
	}
	if _, err := os.Stat(marker); err != nil {
		t.Fatal(err)
	}
}

func TestProbeOffDoesNotRunCandidate(t *testing.T) {
	bin := buildVerprobe(t)
	marker := filepath.Join(t.TempDir(), "ran")
	p := testProbe()
	p.LookPath = func(name string) (string, error) {
		if name == "git" {
			return bin, nil
		}
		return "", errors.New("not found")
	}
	p.VersionOf = func(path string, args []string, timeout time.Duration) VersionProbeResult {
		if path != bin {
			t.Errorf("应执行 LookPath 路径 %s，得到 %s", bin, path)
		}
		if len(args) != 1 || args[0] != "--version" {
			t.Errorf("应使用冻结 argv，得到 %v", args)
		}
		return ProbeToolVersion(path, []string{"-touch", marker}, timeout)
	}
	_, _ = CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}})
	if _, err := os.Stat(marker); err == nil {
		t.Fatal("未开 probe-version 不得执行候选")
	}
	doc, _ := CaptureEx(p, CaptureConfig{Scope: Scope{Tools: true}, ProbeVersion: true})
	if _, err := os.Stat(marker); err != nil {
		t.Fatalf("开启后应执行 LookPath 路径：%v doc=%+v", err, doc.Tools[0])
	}
	if doc.Tools[0].Version != nil {
		t.Fatalf("-touch 无版本行应为 null：%+v", doc.Tools[0])
	}
}

func TestProbeFloodAndHangReaped(t *testing.T) {
	bin := buildVerprobe(t)
	start := time.Now()
	flood := ProbeToolVersion(bin, []string{"-flood"}, time.Second)
	if flood.Line != "fixture 1.2.3" || flood.TimedOut || flood.NonZero || flood.StartErr != "" {
		t.Fatalf("大量输出仍应取首行：%+v", flood)
	}
	if time.Since(start) > 2*time.Second {
		t.Fatalf("大量输出耗时过长：%s", time.Since(start))
	}

	// 200ms 是生产调用的真实超时。从父侧取得本次进程的 PID，
	// 避免把夹具能否在这段时间内完成启动和写盘混入超时检查。
	var startedPID int
	original := attachVersionTree
	defer func() { attachVersionTree = original }()
	attachVersionTree = func(cmd *exec.Cmd) error {
		startedPID = cmd.Process.Pid
		return original(cmd)
	}
	start = time.Now()
	hang := ProbeToolVersion(bin, []string{"-hang"}, 200*time.Millisecond)
	elapsed := time.Since(start)
	if !hang.TimedOut || elapsed < 200*time.Millisecond || elapsed > 2*time.Second {
		t.Fatalf("200ms 探测没有按时超时：%s %+v", elapsed, hang)
	}
	assertVersionProbeReaped(t, startedPID)

	// 独立核对夹具的就绪回执，仍要求读取真实 PID、核实存活、取消并确认回收。
	pidFile := filepath.Join(t.TempDir(), "pid")
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	done := make(chan VersionProbeResult, 1)
	go func() { done <- ProbeToolVersionContext(ctx, bin, []string{"-hang", pidFile}, 5*time.Second) }()
	deadline := time.Now().Add(3 * time.Second)
	var pidRaw []byte
	var err error
	for {
		pidRaw, err = os.ReadFile(pidFile)
		if err == nil && len(pidRaw) > 0 || time.Now().After(deadline) {
			break
		}
		time.Sleep(10 * time.Millisecond)
	}
	pid, parseErr := strconv.Atoi(strings.TrimSpace(string(pidRaw)))
	alive := err == nil && parseErr == nil && pid > 0 && processStillRunning(pid)
	cancel()
	result := <-done
	if !alive || pid != startedPID || !result.TimedOut {
		t.Fatalf("夹具就绪或取消失败：PID=%q，实际=%d，读取=%v，解析=%v，存活=%v，结果=%+v", pidRaw, startedPID, err, parseErr, alive, result)
	}
	assertVersionProbeReaped(t, pid)
}

func assertVersionProbeReaped(t *testing.T, pid int) {
	t.Helper()
	if pid <= 0 {
		t.Fatalf("未获得探测 PID：%d", pid)
	}
	deadline := time.Now().Add(2 * time.Second)
	for processStillRunning(pid) && time.Now().Before(deadline) {
		time.Sleep(20 * time.Millisecond)
	}
	if processStillRunning(pid) {
		t.Fatalf("超时后进程 %d 仍在", pid)
	}
}

func TestProbeDefaultTimeoutIsOneSecond(t *testing.T) {
	bin := buildVerprobe(t)
	start := time.Now()
	res := ProbeToolVersion(bin, []string{"-hang"}, 0)
	elapsed := time.Since(start)
	if !res.TimedOut {
		t.Fatalf("timeout<=0 应使用 1s：%+v", res)
	}
	if elapsed < 700*time.Millisecond || elapsed > 3*time.Second {
		t.Fatalf("默认超时应约 1s，实际 %s", elapsed)
	}
}
