package cli

import (
	"encoding/json"
	"errors"
	"io"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

type stubRunner struct {
	lookErr  error
	code     int
	startErr error
	looked   string
	ran      bool
}

func (s *stubRunner) LookPath(file string) (string, error) {
	s.looked = file
	if s.lookErr != nil {
		return "", s.lookErr
	}
	return file, nil
}

func (s *stubRunner) Run(path string, args []string, stdin io.Reader, stdout, stderr io.Writer) (ChildStatus, error) {
	s.ran = true
	return ChildStatus{Code: s.code}, s.startErr
}

func runCLIWith(runner Runner, args ...string) (stdout, stderr string, exit int) {
	var out, errb strings.Builder
	exit = RunWith(args, &out, &errb, false, runner)
	return out.String(), errb.String(), exit
}

func TestRunMissingDashDashIsUsage(t *testing.T) {
	out, _, exit := runCLI("--json", "run", "cmd", "/c", "exit", "1")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandRun || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("%+v", env)
	}
}

func TestRunEmptyArgvIsUsage(t *testing.T) {
	out, _, exit := runCLI("--json", "run", "--")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandRun || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("%+v", env)
	}
}

func TestRunExtraBeforeDashDashIsUsage(t *testing.T) {
	out, _, exit := runCLI("--json", "run", "extra", "--", "cmd")
	if exit != core.ExitUsage {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandRun || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("%+v", env)
	}
}

func TestRunLookPathNotFound(t *testing.T) {
	st := &stubRunner{lookErr: errors.New("not found")}
	out, errb, exit := runCLIWith(st, "--json", "run", "--", "nosuch-exitx-cmd")
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d out=%s err=%s", exit, out, errb)
	}
	if st.ran {
		t.Fatal("LookPath 失败不应 Run")
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Command != core.CommandRun || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
		t.Fatalf("%+v", env)
	}
}

func TestRunSpawnFailed(t *testing.T) {
	st := &stubRunner{startErr: errors.New("denied")}
	out, _, exit := runCLIWith(st, "--json", "run", "--", "cmd")
	if exit != core.ExitSpawnFailed {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.OK || env.Error == nil || env.Error.Code != core.CodeSpawnFailed || env.Command != core.CommandRun {
		t.Fatalf("%+v", env)
	}
}

func TestRunDoesNotPassThroughChildCode(t *testing.T) {
	st := &stubRunner{code: 1}
	out, _, exit := runCLIWith(st, "--json", "run", "--", "false")
	if exit != core.ExitOK {
		t.Fatalf("自身应 0，得到 %d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Command != core.CommandRun || env.Result == nil || env.Result.Code == nil || *env.Result.Code != 1 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Input != "1" || len(env.Result.Argv) != 1 || env.Result.Argv[0] != "false" {
		t.Fatalf("result=%+v", env.Result)
	}
}

func TestRunDomainPosixFiltersWin32(t *testing.T) {
	args := append([]string{"--json", "--domain", "posix", "run", "--"}, exitOneArgv()...)
	out, errb, exit := runCLI(args...)
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s err=%s", exit, out, errb)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Command != core.CommandRun || env.Result == nil || len(env.Result.Matches) != 1 || env.Result.Matches[0].Domain != core.DomainPOSIX {
		t.Fatalf("%+v", env.Result)
	}
}

func TestRunZeroCodeStillHasCodeField(t *testing.T) {
	st := &stubRunner{code: 0}
	out, _, exit := runCLIWith(st, "--json", "run", "--", "true")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	if !strings.Contains(out, `"code": 0`) && !strings.Contains(out, `"code":0`) {
		t.Fatalf("code=0 应出现在 JSON：%s", out)
	}
}

func TestSignedCodeNotConfusedWithRunDashDash(t *testing.T) {
	out, _, exit := runCLI("--json", "-1073741819")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d out=%s", exit, out)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	if env.Command != core.CommandName || env.Result == nil || env.Result.Value.Unsigned != 0xC0000005 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Argv != nil || env.Result.Code != nil {
		t.Fatalf("平坦解释不应含 argv/code：%+v", env.Result)
	}
}

func TestNormalExit143IsNotSignal(t *testing.T) {
	stdout, stderr, code := runCLI("--json", "run", "--", helperPath(t), "exit", "143")
	var env output.Envelope
	if code != 0 || stderr != "" || json.Unmarshal([]byte(stdout), &env) != nil || !env.OK || env.Command != core.CommandRun || env.Result == nil ||
		env.Result.Code == nil || *env.Result.Code != 143 || env.Result.Input != "143" || env.Result.Value.Hex != "0x8F" || strings.Contains(stdout, "\"signal\":") {
		t.Fatalf("exit=%d out=%s err=%s", code, stdout, stderr)
	}
}
