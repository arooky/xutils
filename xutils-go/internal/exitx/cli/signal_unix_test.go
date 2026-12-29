//go:build unix

package cli

import (
	"encoding/json"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"syscall"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

func TestRealRunnerUnixSignalExitCode(t *testing.T) {
	dir := t.TempDir()
	bin := filepath.Join(dir, "signal-helper")
	cmd := exec.Command("go", "build", "-o", bin, "./internal/exitx/cli/testdata/signalhelper")
	cmd.Dir = moduleRoot(t)
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("构建 signalhelper：%v\n%s", err, out)
	}
	status, err := (RealRunner{}).Run(bin, nil, nil, nil, nil)
	want := core.TerminationSignal{Number: int(syscall.SIGTERM), Name: "SIGTERM"}
	if err != nil || status.Signal == nil || *status.Signal != want {
		t.Fatalf("信号终止状态 %+v 错误 %v", status.Signal, err)
	}
	stdout, stderr, exit := runCLI("--json", "--domain", "win32", "run", "--", bin)
	var env output.Envelope
	if exit != 0 || stderr != "" || json.Unmarshal([]byte(stdout), &env) != nil || env.Command != core.CommandRun || !env.OK || env.Error != nil ||
		!reflect.DeepEqual(env.Result, &core.ExplainReport{Argv: []string{bin}, Signal: &want, Matches: []core.Match{}}) {
		t.Fatalf("exit=%d out=%s err=%s", exit, stdout, stderr)
	}
	for _, field := range []string{"code", "input", "value"} {
		if strings.Contains(stdout, "\""+field+"\":") {
			t.Fatalf("信号报告不应含 %q：%s", field, stdout)
		}
	}
	stdout, stderr, exit = runCLI("-v", "run", "--", bin)
	if exit != 0 || stdout != "终止信号：SIGTERM（15），来自直接子进程的等待状态。\n" || !strings.Contains(stderr, "signal=SIGTERM number=15") || strings.Contains(stderr, "bits=") {
		t.Fatalf("exit=%d out=%s err=%s", exit, stdout, stderr)
	}
	stdout, stderr, exit = runCLI("-q", "run", "--", bin)
	if exit != 0 || stdout != "SIGTERM\n" || stderr != "" {
		t.Fatalf("exit=%d out=%s err=%s", exit, stdout, stderr)
	}
	stdout, stderr, exit = runCLI("run", "--", helperPath(t), "exit", "143")
	if exit != 0 || stderr != "" || !strings.HasPrefix(stdout, "正常退出，退出码：143") ||
		!strings.Contains(stdout, "按 Shell 约定") || strings.Contains(stdout, "终止信号：") {
		t.Fatalf("数字 143 不能证明进程被终止：exit=%d out=%s err=%s", exit, stdout, stderr)
	}
}
