package cli

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

func buildVersionFixture(t *testing.T) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), exeName("versionfixture"))
	cmd := exec.Command("go", "build", "-o", p, "../core/testdata/verprobe")
	if b, e := cmd.CombinedOutput(); e != nil {
		t.Fatalf("%v %s", e, b)
	}
	return p
}

// Windows仅在此辅助进程建立隐藏私有控制台；不向用户控制台或无关进程发信号。
func TestDriftxCancellationHelper(t *testing.T) {
	if os.Getenv("DRIFTX_CANCELLATION_HELPER") != "1" {
		return
	}
	index := 0
	for index < len(os.Args) && os.Args[index] != "--" {
		index++
	}
	args := os.Args[index+1:]
	bin, fixture, mode, signalName, action := args[0], args[1], args[2], args[3], args[4]
	if e := prepareDriftxSignalConsole(); e != nil {
		t.Fatal(e)
	}
	dir := t.TempDir()
	alias := filepath.Join(dir, exeName("git"))
	raw, e := os.ReadFile(fixture)
	if e != nil {
		t.Fatal(e)
	}
	if e = os.WriteFile(alias, raw, 0700); e != nil {
		t.Fatal(e)
	}
	sentinel := exec.Command(fixture, "-hold", filepath.Join(dir, "sentinel.pid"))
	if e = sentinel.Start(); e != nil {
		t.Fatal(e)
	}
	defer func() { _ = sentinel.Process.Kill(); _ = sentinel.Wait() }()
	target := filepath.Join(dir, "snapshot.json")
	old := []byte(`{"schema":"driftx.snapshot.v1","os":"synthetic","arch":"synthetic","path":[],"tools":[],"env":[]}`)
	if e = os.WriteFile(target, old, 0600); e != nil {
		t.Fatal(e)
	}
	output := target
	if action == "snapshot" {
		output = filepath.Join(dir, "new.json")
	}
	pidfile := filepath.Join(dir, "descendant.pid")
	cmd := exec.Command(bin, action, "--scope", "tools", "--probe-version", "--json", output)
	configureDriftxSignalProcess(cmd)
	cmd.Env = append(acceptanceEnv(dir), "DRIFTX_PROBE_TREE_PIDFILE="+pidfile, "DRIFTX_PROBE_TREE_MODE="+mode)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if e = cmd.Start(); e != nil {
		t.Fatal(e)
	}
	defer cmd.Process.Kill()
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	var pid int
	deadline := time.Now().Add(4 * time.Second)
	for {
		if raw, e := os.ReadFile(pidfile); e == nil {
			pid, _ = strconv.Atoi(strings.TrimSpace(string(raw)))
			if pid > 0 {
				break
			}
		}
		select {
		case e := <-done:
			t.Fatalf("取消前未就绪：%v %q %q", e, stdout.String(), stderr.String())
		default:
		}
		if time.Now().After(deadline) {
			t.Fatal("自建后代未就绪")
		}
		time.Sleep(5 * time.Millisecond)
	}
	child, _ := os.FindProcess(pid)
	defer child.Kill()
	started := time.Now()
	want, e := sendDriftxSignal(cmd.Process, signalName)
	if e != nil {
		t.Fatal(e)
	}
	select {
	case e := <-done:
		exit, ok := e.(*exec.ExitError)
		if !ok || exit.ExitCode() != want {
			t.Fatalf("真实取消退出：%v stdout=%q stderr=%q", e, stdout.String(), stderr.String())
		}
	case <-time.After(3 * time.Second):
		t.Fatal("取消未及时退出")
	}
	if stdout.Len() != 0 || !strings.Contains(stderr.String(), "已取消") {
		t.Fatalf("取消发布了业务输出或缺诊断：%q %q", stdout.String(), stderr.String())
	}
	if action == "snapshot" {
		if _, err := os.Lstat(output); !os.IsNotExist(err) {
			t.Fatalf("取消后发布快照：%v", err)
		}
	}
	current, e := os.ReadFile(target)
	if e != nil || !bytes.Equal(current, old) {
		t.Fatal("取消改写了原快照/基线")
	}
	deadline = time.Now().Add(500 * time.Millisecond)
	for procAlive(pid) && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	if procAlive(pid) {
		t.Fatal("取消遗留忽略信号的后代")
	}
	if !procAlive(sentinel.Process.Pid) {
		t.Fatal("取消误杀无关哨兵")
	}
	fmt.Printf("action=%s mode=%s signal=%s exit=%d elapsed=%s descendant=%d stopped sentinel=%d alive=true target=unchanged\n", action, mode, signalName, want, time.Since(started), pid, sentinel.Process.Pid)
}

func TestCLICancellationStopsProbeTreeAndPreservesTarget(t *testing.T) {
	bin, fixture := acceptanceBinary(t), buildVersionFixture(t)
	for _, mode := range []string{"wait", "quick"} {
		for _, name := range driftxRuntimeSignals() {
			for _, action := range []string{"snapshot", "check"} {
				t.Run(action+"/"+mode+"/"+name, func(t *testing.T) {
					ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
					defer cancel()
					cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestDriftxCancellationHelper$", "-test.v", "--", bin, fixture, mode, name, action)
					cmd.Env = append(os.Environ(), "DRIFTX_CANCELLATION_HELPER=1")
					if b, e := cmd.CombinedOutput(); e != nil || ctx.Err() != nil {
						t.Fatalf("%v context=%v\n%s", e, ctx.Err(), b)
					} else {
						t.Logf("%s", b)
					}
				})
			}
		}
	}
}
