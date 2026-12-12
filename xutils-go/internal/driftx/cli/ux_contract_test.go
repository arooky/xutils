package cli

import (
	"bytes"
	"errors"
	"io"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func buildCompletionCanary(t *testing.T) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), exeName("canary"))
	cmd := exec.Command("go", "build", "-o", p, "./testdata/completioncanary")
	if b, e := cmd.CombinedOutput(); e != nil {
		t.Fatalf("%v %s", e, b)
	}
	return p
}

func TestActionHelpRoutingAndFilteredOptions(t *testing.T) {
	for _, action := range []string{"snapshot", "diff", "check"} {
		for _, args := range [][]string{{action, "--help"}, {"--json", action, "target", "--help"}, {action, "target", "--scope", "path", "--help"}} {
			out, stderr, code := runCLI(args...)
			if code != 0 || stderr != "" || !strings.Contains(out, "driftx "+action+" —") {
				t.Fatalf("%v %d %q %q", args, code, out, stderr)
			}
			if action == "diff" && strings.Contains(out, "--probe-version") {
				t.Fatal("diff帮助展示无关采集flag")
			}
			if action == "check" && strings.Contains(out, "--dry-run") {
				t.Fatal("check帮助展示无关写入flag")
			}
		}
	}
}

func TestCompletionManagementIsStandalone(t *testing.T) {
	for _, args := range [][]string{{"--completion", "fish"}, {"--completion", "bash", "snapshot"}, {"snapshot", "--completion", "bash"}, {"--json", "--completion", "pwsh"}, {"--completion", "bash", "--help"}, {"--completion", "zsh", "--", "x"}, {"--completion", "bash", "--completion", "bash"}} {
		out, stderr, code := runCLIWith(bombProbe(t), args...)
		if code != 2 || out != "" || stderr == "" {
			t.Fatalf("%v -> %d %q %q", args, code, out, stderr)
		}
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, stderr, code := runCLIWith(bombProbe(t), "--completion", shell)
		if code != 0 || out == "" || stderr != "" {
			t.Fatalf("%s -> %d %q", shell, code, stderr)
		}
	}
}

type failingOutput struct {
	short bool
	calls int
}

func (w *failingOutput) Write(p []byte) (int, error) {
	w.calls++
	if w.short {
		return len(p) / 2, nil
	}
	return 0, errors.New("合成输出失败")
}
func TestOwnOutputFailuresReturnOne(t *testing.T) {
	for _, short := range []bool{false, true} {
		for _, args := range [][]string{{"--help"}, {"snapshot", "target", "--help"}, {"--version"}, {"--completion", "bash"}, {"snapshot", "--dry-run", "--scope", "path", "env.json"}, {"snapshot", "--dry-run", "--scope", "path", "env.json", "--json"}, {"snapshot", "--dry-run", "--scope", "env", "--env-state-only", "env.json", "--json"}, {"--json", "unknown"}, {"--json", "--unknown"}} {
			out := &failingOutput{short: short}
			var stderr bytes.Buffer
			code := RunWith(args, out, &stderr, false, syntheticProbe())
			if code != 1 || out.calls != 1 || strings.Count(stderr.String(), "无法写入输出") != 1 {
				t.Fatalf("%v short=%v -> %d calls=%d %q", args, short, code, out.calls, stderr.String())
			}
		}
	}
}

var _ io.Writer = (*failingOutput)(nil)
