//go:build unix

package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"github.com/xutils/xutils-go/internal/retryx/core"
	"github.com/xutils/xutils-go/internal/retryx/output"
)

func TestRun_UnixFileMode644Is126(t *testing.T) {
	notExe := filepath.Join(t.TempDir(), "not-a-binary.txt")
	if err := os.WriteFile(notExe, []byte("not a binary"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(notExe, 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI([]string{"--json", "-n", "1", "--", notExe})
	assertStartFailed(t, out, errb, exit, 1)
}

func TestRun_UnixDirectoryCommandIs126(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "not-a-command")
	if err := os.Mkdir(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI([]string{"--json", "-n", "1", "--", dir})
	assertStartFailed(t, out, errb, exit, 1)
}

func TestRun_UnixRetryOnExit126(t *testing.T) {
	notExe := filepath.Join(t.TempDir(), "not-a-binary.txt")
	if err := os.WriteFile(notExe, []byte("not a binary"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(notExe, 0o644); err != nil {
		t.Fatal(err)
	}
	out, errb, exit := runCLI([]string{
		"--json", "--delay", "1ms", "--max-attempts", "2", "--retry-on-exit", "126", "--", notExe,
	})
	assertStartFailed(t, out, errb, exit, 2)
}

func TestRun_UnixMissingCommandDoesNotRetry(t *testing.T) {
	out, errb, exit := runCLI([]string{"--json", "--max-attempts", "3", "--delay", "1ms", "--", "nonexist-command-xyz"})
	if exit != 127 {
		t.Fatalf("不存在的命令应为 127，得到 %d stderr=%s stdout=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
		t.Fatalf("未找到不得进入重试：ok=%v result=%v err=%v", env.OK, env.Result, env.Error)
	}
}

func TestRun_UnixExplicitMissingPathDoesNotRetry(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "no-such-file")
	out, errb, exit := runCLI([]string{"--json", "--max-attempts", "3", "--delay", "1ms", "--", missing})
	if exit != 127 {
		t.Fatalf("显式路径不存在应为 127，得到 %d stderr=%s stdout=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
		t.Fatalf("不存在的显式路径不得进入重试：ok=%v result=%v err=%v", env.OK, env.Result, env.Error)
	}
}

func assertStartFailed(t *testing.T, out, errb string, exit, attempts int) {
	t.Helper()
	if exit != 126 {
		t.Fatalf("找到但无法启动应为 126，得到 %d stderr=%s stdout=%s", exit, errb, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Error == nil || env.Error.Code == core.CodeCommandNotFound || env.Result == nil || env.Result.FinalExitCode != 126 {
		t.Fatalf("126 的 error.code 不得是 command_not_found：exit=%d result=%+v err=%v", exit, env.Result, env.Error)
	}
	if env.Result.AttemptsUsed != attempts || len(env.Result.History) != attempts {
		t.Fatalf("attempts=%d history=%d，期望 %d", env.Result.AttemptsUsed, len(env.Result.History), attempts)
	}
	for _, rec := range env.Result.History {
		if rec.ExitCode != 126 {
			t.Fatalf("每次尝试应为 126：%+v", env.Result.History)
		}
	}
}
