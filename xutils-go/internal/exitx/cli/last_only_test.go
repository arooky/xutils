package cli

import (
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

func TestLastIgnoresOtherVariablesAndParentStatus(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	t.Setenv("ERRORLEVEL", "1")
	// Windows 环境块不区分大小写，LastExitCode 与 LASTEXITCODE 是同一个变量。
	// 下面会清掉 LASTEXITCODE；能单独证明的是：不读 ERRORLEVEL，也不写回环境。
	t.Setenv("LastExitCode", "1")
	t.Setenv(core.EnvLastExit, "sentinel")
	if err := os.Unsetenv(core.EnvLastExit); err != nil {
		t.Fatal(err)
	}

	stdout, stderr, exit := runCLI("--json", "last")
	assertNoCanary(t, stdout, stderr)
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d stdout=%s stderr=%q", exit, stdout, stderr)
	}
	env := decodeEnv(t, stdout)
	if env.OK || env.Command != core.CommandLast || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNoLast {
		t.Fatalf("%+v", env)
	}
	if env.Error.Code == core.CodeInvalidInput || env.Error.Code == core.CodeCommandNotFound {
		t.Fatalf("缺失应是 no_last，得到 %s", env.Error.Code)
	}
	if strings.Contains(stdout, "general_error") || strings.Contains(stderr, "general_error") {
		t.Fatal("不应把 ERRORLEVEL/LastExitCode 解释成 1")
	}
	if _, present := os.LookupEnv(core.EnvLastExit); present {
		t.Fatal("last 不应写入 LASTEXITCODE")
	}
	if os.Getenv("ERRORLEVEL") != "1" {
		t.Fatal("last 不应改写 ERRORLEVEL")
	}
}

func TestLastInvalidIsNoLastNotUnknown(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	cases := []struct {
		in  string
		msg string
	}{
		{"", "LASTEXITCODE 为空，不是十进制整数"},
		{"   ", "LASTEXITCODE 为空，不是十进制整数"},
		{"foo", "LASTEXITCODE=foo: 不是十进制整数"},
		{"0x10", "LASTEXITCODE=0x10: 不是十进制整数"},
		{"0X1", "LASTEXITCODE=0X1: 不是十进制整数"},
		{"1.5", "LASTEXITCODE=1.5: 不是十进制整数"},
		{"4294967296", "LASTEXITCODE=4294967296: 不是十进制整数"},
		{"-2147483649", "LASTEXITCODE=-2147483649: 不是十进制整数"},
		{"++1", "LASTEXITCODE=++1: 不是十进制整数"},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			t.Setenv(core.EnvLastExit, c.in)
			stdout, stderr, exit := runCLI("--json", "-q", "last")
			assertNoCanary(t, stdout, stderr)
			if exit != core.ExitInvalidInput {
				t.Fatalf("exit=%d stdout=%s stderr=%q", exit, stdout, stderr)
			}
			if stdout == "unknown\n" || strings.Contains(stdout, `"ok": true`) {
				t.Fatalf("非法 LASTEXITCODE 不是 unknown：%s", stdout)
			}
			if stderr != "exitx: 错误："+c.msg+"\n" {
				t.Fatalf("stderr=%q", stderr)
			}
			env := decodeEnv(t, stdout)
			if env.Command != core.CommandLast || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNoLast {
				t.Fatalf("%+v", env)
			}
			if env.Error.Message != c.msg {
				t.Fatalf("message=%q", env.Error.Message)
			}
		})
	}
}

func TestLastLegalUnknownIsSuccess(t *testing.T) {
	t.Setenv(core.EnvLastExit, "-2147483648")
	stdout, stderr, exit := runCLI("-q", "last")
	if exit != 0 || stdout != "unknown\n" || stderr != "" {
		t.Fatalf("exit=%d stdout=%q stderr=%q", exit, stdout, stderr)
	}

	js, jsErr, exit := runCLI("--json", "last")
	if exit != 0 || jsErr != "" {
		t.Fatalf("exit=%d stderr=%q stdout=%s", exit, jsErr, js)
	}
	env := decodeEnv(t, js)
	if !env.OK || env.Command != core.CommandLast || env.Error != nil || env.Result == nil {
		t.Fatalf("%+v", env)
	}
	if env.Result.Input != "-2147483648" || env.Result.Value.Unsigned != 2147483648 || env.Result.Value.Signed != -2147483648 || env.Result.Value.Hex != "0x80000000" {
		t.Fatalf("value=%+v input=%s", env.Result.Value, env.Result.Input)
	}
	if uint32(env.Result.Value.Signed) != env.Result.Value.Unsigned {
		t.Fatal("位模式不一致")
	}
	if len(env.Result.Matches) != 0 || env.Result.Code != nil || env.Result.Argv != nil {
		t.Fatalf("result=%+v", env.Result)
	}
}

func TestLastDoesNotSeePreviousProcessExit(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	t.Setenv(core.EnvLastExit, "sentinel")
	if err := os.Unsetenv(core.EnvLastExit); err != nil {
		t.Fatal(err)
	}
	bin := helperPath(t)
	code, startErr := (RealRunner{}).Run(bin, []string{"exit", "9"}, nil, nil, nil)
	if startErr != nil || code.Signal != nil || code.Code != 9 {
		t.Fatalf("合成进程应退出 9，status=%+v err=%v", code, startErr)
	}
	if _, present := os.LookupEnv(core.EnvLastExit); present {
		t.Fatal("子进程退出后环境里仍不应出现 LASTEXITCODE")
	}
	stdout, stderr, exit := runCLI("--json", "last")
	assertNoCanary(t, stdout, stderr)
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d stdout=%s", exit, stdout)
	}
	env := decodeEnv(t, stdout)
	if env.Error == nil || env.Error.Code != core.CodeNoLast || env.Result != nil {
		t.Fatalf("%+v", env)
	}
	if strings.Contains(stdout, `"unsigned": 9`) || strings.Contains(stdout, `"input": "9"`) {
		t.Fatalf("不应读到子进程码 9：%s", stdout)
	}
}
