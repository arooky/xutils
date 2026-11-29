package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

func TestMain(m *testing.M) {
	code := m.Run()
	if binsDir != "" {
		_ = os.RemoveAll(binsDir)
	}
	os.Exit(code)
}

var (
	binsOnce  sync.Once
	binsDir   string
	binsErr   error
	helperBin string
	exitxBin  string
)

func moduleRoot(t *testing.T) string {
	t.Helper()
	_, file, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("无法定位测试文件")
	}
	root := filepath.Clean(filepath.Join(filepath.Dir(file), "..", "..", ".."))
	if _, err := os.Stat(filepath.Join(root, "go.mod")); err != nil {
		t.Fatalf("模块根 %s：%v", root, err)
	}
	return root
}

func helperPath(t *testing.T) string {
	t.Helper()
	root := moduleRoot(t)
	binsOnce.Do(func() {
		dir, err := os.MkdirTemp("", "exitx-argsink-")
		if err != nil {
			binsErr = err
			return
		}
		binsDir = dir
		name := "argsink"
		if runtime.GOOS == "windows" {
			name += ".exe"
		}
		helperBin = filepath.Join(dir, name)
		cmd := exec.Command("go", "build", "-o", helperBin, "./internal/exitx/cli/testdata/argsink")
		cmd.Dir = root
		out, err := cmd.CombinedOutput()
		if err != nil {
			binsErr = errors.New(string(out) + "\n" + err.Error())
			return
		}
		exitxName := "exitx"
		if runtime.GOOS == "windows" {
			exitxName += ".exe"
		}
		exitxBin = filepath.Join(dir, exitxName)
		buildExitx := exec.Command("go", "build", "-o", exitxBin, "./cmd/exitx")
		buildExitx.Dir = root
		out, err = buildExitx.CombinedOutput()
		if err != nil {
			binsErr = errors.New(string(out) + "\n" + err.Error())
		}
	})
	if binsErr != nil {
		t.Fatal(binsErr)
	}
	return helperBin
}

func builtExitx(t *testing.T) string {
	t.Helper()
	helperPath(t)
	if exitxBin == "" {
		t.Fatal("未生成 exitx 产物")
	}
	return exitxBin
}

func runWithTimeout(t *testing.T, timeout time.Duration, args ...string) (string, string, int) {
	t.Helper()
	pr, pw, err := os.Pipe()
	if err != nil {
		t.Fatal(err)
	}
	defer pr.Close()
	var stderr bytes.Buffer
	readDone := make(chan error, 1)
	go func() {
		_, err := io.Copy(&stderr, pr)
		readDone <- err
	}()
	var stdout bytes.Buffer
	type result struct{ code int }
	done := make(chan result, 1)
	go func() {
		done <- result{RunWith(args, &stdout, pw, false, RealRunner{})}
	}()
	var code int
	select {
	case r := <-done:
		code = r.code
	case <-time.After(timeout):
		_ = pw.Close()
		t.Fatalf("超过 %s：子进程双流可能死锁", timeout)
	}
	_ = pw.Close()
	select {
	case err := <-readDone:
		if err != nil {
			t.Fatal(err)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("关闭 stderr 管道后仍读不完")
	}
	return stdout.String(), stderr.String(), code
}

func TestBuiltBinaryExactBytes(t *testing.T) {
	bin := builtExitx(t)
	cases := []struct {
		name   string
		args   []string
		stdout string
	}{
		{"version", []string{"--version"}, "exitx 0.4.2\n"},
		{"quiet_unknown", []string{"-q", "42"}, "unknown\n"},
		{"json_unknown", []string{"--json", "42"}, "{\n  \"tool\": \"exitx\",\n  \"version\": \"0.4.2\",\n  \"command\": \"exitx\",\n  \"ok\": true,\n  \"result\": {\n    \"input\": \"42\",\n    \"value\": {\n      \"unsigned\": 42,\n      \"signed\": 42,\n      \"hex\": \"0x2A\"\n    },\n    \"matches\": []\n  },\n  \"error\": null\n}\n"},
		{"json_min_int32", []string{"--json", "-2147483648"}, "{\n  \"tool\": \"exitx\",\n  \"version\": \"0.4.2\",\n  \"command\": \"exitx\",\n  \"ok\": true,\n  \"result\": {\n    \"input\": \"-2147483648\",\n    \"value\": {\n      \"unsigned\": 2147483648,\n      \"signed\": -2147483648,\n      \"hex\": \"0x80000000\"\n    },\n    \"matches\": []\n  },\n  \"error\": null\n}\n"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			cmd := exec.Command(bin, c.args...)
			var stdout, stderr bytes.Buffer
			cmd.Stdout = &stdout
			cmd.Stderr = &stderr
			err := cmd.Run()
			if err != nil {
				t.Fatalf("产物退出失败：%v stderr=%q stdout=%q", err, stderr.String(), stdout.String())
			}
			if stdout.String() != c.stdout {
				t.Fatalf("stdout 字节不符\n got: %q\nwant: %q", stdout.String(), c.stdout)
			}
			if stderr.Len() != 0 {
				t.Fatalf("stderr=%q", stderr.String())
			}
		})
	}
}

func TestRunUsageDoesNotSpawn(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	cases := []struct {
		name string
		args []string
		msg  string
	}{
		{"missing_dash", []string{"--json", "run", "cmd"}, "run 必须使用 -- 分隔选项与外部命令"},
		{"signed_token_without_dash", []string{"--json", "run", "-1"}, "run 必须使用 -- 分隔选项与外部命令"},
		{"empty_argv", []string{"--json", "run", "--"}, "run 缺少要执行的命令"},
		{"extra_before_dash", []string{"--json", "run", "extra", "--", "cmd"}, "run 与 -- 之间不得再有位置参数"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			st := &stubRunner{code: 9}
			stdout, stderr, exit := runCLIWith(st, c.args...)
			assertNoCanary(t, stdout, stderr)
			if st.looked != "" || st.ran {
				t.Fatalf("用法错误不应 LookPath/Run looked=%q ran=%v", st.looked, st.ran)
			}
			if exit != core.ExitUsage {
				t.Fatalf("exit=%d stdout=%s stderr=%q", exit, stdout, stderr)
			}
			if stderr != "exitx: 错误："+c.msg+"\n" {
				t.Fatalf("stderr=%q", stderr)
			}
			env := decodeEnv(t, stdout)
			if env.OK || env.Command != core.CommandRun || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUsageError || env.Error.Message != c.msg {
				t.Fatalf("%+v", env)
			}
		})
	}
}

func TestRunLookPathMissIsNotFound(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	missing := filepath.Join(t.TempDir(), "missing-exitx-bin.exe")
	stdout, stderr, exit := runCLI("--json", "run", "--", missing)
	assertNoCanary(t, stdout, stderr)
	if exit != core.ExitNotFound {
		t.Fatalf("exit=%d 期望 4\nstdout=%s\nstderr=%q", exit, stdout, stderr)
	}
	if !strings.HasPrefix(stderr, "exitx: 错误：找不到可执行文件：") {
		t.Fatalf("stderr=%q", stderr)
	}
	if !strings.Contains(stderr, missing) {
		t.Fatalf("stderr 应点名缺失路径：%q", stderr)
	}
	env := decodeEnv(t, stdout)
	if env.OK || env.Command != core.CommandRun || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeCommandNotFound {
		t.Fatalf("%+v", env)
	}
	if _, err := os.Stat(missing); !os.IsNotExist(err) {
		t.Fatalf("不应创建缺失的可执行文件：%v", err)
	}
}

func TestRunBogusExecutableIsSpawnFailed(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	path := filepath.Join(t.TempDir(), "not-a-real-exitx.exe")
	if err := os.WriteFile(path, []byte("not a real executable\n"), 0o755); err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS != "windows" {
		if err := os.Chmod(path, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	resolved, lookErr := (RealRunner{}).LookPath(path)
	if lookErr != nil {
		t.Fatalf("夹具应能通过 LookPath，得到 %v", lookErr)
	}
	code, startErr := (RealRunner{}).Run(resolved, nil, nil, io.Discard, io.Discard)
	if startErr == nil {
		t.Fatalf("无效可执行文件应启动失败，却得到退出码 %d", code)
	}
	var ee *exec.ExitError
	if errors.As(startErr, &ee) {
		t.Fatalf("启动失败不应变成 ExitError（否则会被当成子进程退出码 %d）", ee.ExitCode())
	}

	stdout, stderr, exit := runCLI("--json", "run", "--", path)
	assertNoCanary(t, stdout, stderr)
	if exit != core.ExitSpawnFailed {
		t.Fatalf("exit=%d 期望 1\nstdout=%s\nstderr=%q", exit, stdout, stderr)
	}
	if !strings.HasPrefix(stderr, "exitx: 错误：无法启动 ") {
		t.Fatalf("stderr=%q", stderr)
	}
	env := decodeEnv(t, stdout)
	if env.OK || env.Command != core.CommandRun || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeSpawnFailed {
		t.Fatalf("%+v", env)
	}
}

func TestRunPassesArgvLiterally(t *testing.T) {
	bin := helperPath(t)
	want := []string{
		"a b",
		`say"hi"`,
		"你好",
		"",
		"café",
		"x&y|z>w",
		"line\nbreak",
		"trail ",
		"-1",
		`"`,
	}
	args := append([]string{"--json", "run", "--", bin, "dump"}, want...)
	stdout, stderr, exit := runWithTimeout(t, 20*time.Second, args...)
	if exit != 0 {
		t.Fatalf("exitx 应退出 0，得到 %d\nstdout=%s\nstderr=%s", exit, stdout, stderr)
	}
	if strings.Contains(stdout, "STDOUT:") || strings.Contains(stdout, "STDERR:") {
		t.Fatalf("子进程输出混入了 stdout：%s", stdout)
	}
	env := decodeEnv(t, stdout)
	if !env.OK || env.Command != core.CommandRun || env.Error != nil || env.Result == nil || env.Result.Code == nil {
		t.Fatalf("%+v", env)
	}
	if *env.Result.Code != 0 || env.Result.Input != "0" {
		t.Fatalf("code/input=%v %s", env.Result.Code, env.Result.Input)
	}
	gotArgv := append([]string{bin, "dump"}, want...)
	if strings.Join(env.Result.Argv, "\x00") != strings.Join(gotArgv, "\x00") {
		t.Fatalf("argv=%#v", env.Result.Argv)
	}
	for _, prefix := range []string{"STDOUT:", "STDERR:"} {
		payload := decodeChildDump(t, stderr, prefix)
		base := strings.ToLower(filepath.Base(payload.Argv0))
		if base != "argsink" && base != "argsink.exe" {
			t.Fatalf("%s argv0=%s，参数被交给了 shell", prefix, payload.Argv0)
		}
		if strings.Join(payload.Args, "\x00") != strings.Join(want, "\x00") {
			t.Fatalf("%s args=%#v", prefix, payload.Args)
		}
	}
}

func TestRunFloodDoesNotDeadlockOrMixJSON(t *testing.T) {
	bin := helperPath(t)
	const floodN = 256 * 1024
	args := []string{"--json", "run", "--", bin, "flood", "17"}
	stdout, stderr, exit := runWithTimeout(t, 20*time.Second, args...)
	if exit != 0 {
		t.Fatalf("非零子进程码时 exitx 仍应退出 0，得到 %d\nstdout=%s", exit, stdout)
	}
	if strings.Contains(stdout, "MARKER-STDOUT") || strings.Contains(stdout, "MARKER-STDERR") || strings.Contains(stdout, strings.Repeat("S", 64)) {
		t.Fatalf("子进程输出混入 JSON stdout，长度 %d", len(stdout))
	}
	if strings.Count(stderr, "S") < floodN || strings.Count(stderr, "E") < floodN {
		t.Fatalf("stderr 未收齐双流 S=%d E=%d len=%d", strings.Count(stderr, "S"), strings.Count(stderr, "E"), len(stderr))
	}
	if !strings.Contains(stderr, "MARKER-STDOUT") || !strings.Contains(stderr, "MARKER-STDERR") {
		t.Fatal("stderr 缺少某一侧标记")
	}
	env := decodeEnv(t, stdout)
	if !env.OK || env.Error != nil || env.Command != core.CommandRun || env.Result == nil || env.Result.Code == nil || *env.Result.Code != 17 {
		t.Fatalf("%+v", env)
	}
	if env.Result.Input != "17" || env.Result.Value.Unsigned != 17 || env.Result.Value.Signed != 17 || env.Result.Value.Hex != "0x11" {
		t.Fatalf("value=%+v input=%s", env.Result.Value, env.Result.Input)
	}
	if len(env.Result.Matches) != 0 {
		t.Fatalf("17 未收录，不应报输入错误：%+v", env.Result.Matches)
	}
	if strings.Join(env.Result.Argv, "\x00") != strings.Join([]string{bin, "flood", "17"}, "\x00") {
		t.Fatalf("argv=%#v", env.Result.Argv)
	}
}

func TestRunNonZeroStaysZeroAndDoesNotSetEnv(t *testing.T) {
	t.Setenv(core.EnvLastExit, "sentinel")
	if err := os.Unsetenv(core.EnvLastExit); err != nil {
		t.Fatal(err)
	}
	wd, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	canary := filepath.Join(t.TempDir(), "canary.txt")
	if err := os.WriteFile(canary, []byte("keep"), 0o644); err != nil {
		t.Fatal(err)
	}
	bin := helperPath(t)
	stdout, stderr, exit := runCLI("run", "--", bin, "exit", "17")
	if exit != 0 {
		t.Fatalf("exit=%d stdout=%q stderr=%q", exit, stdout, stderr)
	}
	if stderr != "" {
		t.Fatalf("无子进程输出时 stderr 应空：%q", stderr)
	}
	if strings.Contains(stdout, "MARKER-STDOUT") {
		t.Fatalf("stdout=%q", stdout)
	}
	if !strings.Contains(stdout, "退出码：17\n") || !strings.Contains(stdout, "未收录的常见码。") {
		t.Fatalf("stdout=%q", stdout)
	}
	if _, present := os.LookupEnv(core.EnvLastExit); present {
		t.Fatal("run 不应把子进程码写入 LASTEXITCODE")
	}
	after, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	if after != wd {
		t.Fatalf("cwd 从 %s 变成 %s", wd, after)
	}
	body, err := os.ReadFile(canary)
	if err != nil {
		t.Fatal(err)
	}
	if string(body) != "keep" {
		t.Fatalf("canary=%q", body)
	}
}

func TestRunWindowsHighBitKeepsSignedView(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("Unix 进程退出码只有 8 位，os.Exit 不能表达 0xC0000005 / 0xFFFFFFFF。字面量位模式已在全平台测试；这条 run 路径未在 Unix 验证。")
	}
	bin := helperPath(t)
	type spec struct {
		name     string
		arg      string
		unsigned uint32
		signed   int32
		hex      string
		code64   int
		input64  string
		code32   int
		input32  string
		match    string
	}
	cases := []spec{
		{
			name: "access_violation", arg: "-1073741819",
			unsigned: 3221225477, signed: -1073741819, hex: "0xC0000005",
			code64: 3221225477, input64: "3221225477",
			code32: -1073741819, input32: "-1073741819",
			match: "STATUS_ACCESS_VIOLATION",
		},
		{
			name: "max_uint32", arg: "-1",
			unsigned: 4294967295, signed: -1, hex: "0xFFFFFFFF",
			code64: 4294967295, input64: "4294967295",
			code32: -1, input32: "-1",
		},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			stdout, stderr, exit := runCLI("--json", "run", "--", bin, "exit", c.arg)
			if exit != 0 {
				t.Fatalf("exit=%d stdout=%s stderr=%q", exit, stdout, stderr)
			}
			if stderr != "" {
				t.Fatalf("stderr=%q", stderr)
			}
			env := decodeEnv(t, stdout)
			if !env.OK || env.Error != nil || env.Result == nil || env.Result.Code == nil {
				t.Fatalf("%+v", env)
			}
			wantCode, wantInput := c.code64, c.input64
			if strconv.IntSize == 32 {
				wantCode, wantInput = c.code32, c.input32
			} else if strconv.IntSize != 64 {
				t.Skipf("int 宽度 %d 未验证", strconv.IntSize)
			}
			if *env.Result.Code != wantCode || env.Result.Input != wantInput {
				t.Fatalf("code=%d input=%s 期望 code=%d input=%s", *env.Result.Code, env.Result.Input, wantCode, wantInput)
			}
			if env.Result.Value.Unsigned != c.unsigned || env.Result.Value.Signed != c.signed || env.Result.Value.Hex != c.hex {
				t.Fatalf("value=%+v", env.Result.Value)
			}
			if uint32(env.Result.Value.Signed) != env.Result.Value.Unsigned {
				t.Fatal("uint32 位模式与 int32 视图不一致")
			}
			found := false
			for _, m := range env.Result.Matches {
				if m.Name == c.match && c.match != "" {
					found = true
				}
			}
			if c.match == "" && len(env.Result.Matches) != 0 {
				t.Fatalf("未收录码不应有匹配：%+v", env.Result.Matches)
			}
			if c.match != "" && !found {
				t.Fatalf("缺少 %s：%+v", c.match, env.Result.Matches)
			}
		})
	}
}

type childDump struct {
	Argv0 string   `json:"argv0"`
	Args  []string `json:"args"`
}

func decodeChildDump(t *testing.T, stderr, prefix string) childDump {
	t.Helper()
	i := strings.Index(stderr, prefix)
	if i < 0 {
		t.Fatalf("stderr 缺少 %s：%q", prefix, stderr)
	}
	rest := stderr[i+len(prefix):]
	var payload childDump
	dec := json.NewDecoder(strings.NewReader(rest))
	if err := dec.Decode(&payload); err != nil {
		t.Fatalf("解析 %s：%v\n%s", prefix, err, rest)
	}
	return payload
}
