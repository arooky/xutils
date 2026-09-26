package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"github.com/xutils/xutils-go/internal/exitx/output"
)

const canaryEnv = "EXITX_CANARY"
const canaryVal = "exitx-canary-SECRET-7f3a"

func TestCLIBoundsExactBytes(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)

	human42 := "值：\n  0x2A\n  42\n  42\n\n未收录的常见码。\n"
	json42 := `{
  "tool": "exitx",
  "version": "0.4.1",
  "command": "exitx",
  "ok": true,
  "result": {
    "input": "42",
    "value": {
      "unsigned": 42,
      "signed": 42,
      "hex": "0x2A"
    },
    "matches": []
  },
  "error": null
}
`
	jsonMin := `{
  "tool": "exitx",
  "version": "0.4.1",
  "command": "exitx",
  "ok": true,
  "result": {
    "input": "-2147483648",
    "value": {
      "unsigned": 2147483648,
      "signed": -2147483648,
      "hex": "0x80000000"
    },
    "matches": []
  },
  "error": null
}
`
	jsonEmpty := `{
  "tool": "exitx",
  "version": "0.4.1",
  "command": "exitx",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_input",
    "message": "状态码为空"
  }
}
`

	cases := []struct {
		name   string
		args   []string
		exit   int
		stdout string
		stderr string
	}{
		{"human_unknown", []string{"42"}, 0, human42, ""},
		{"quiet_unknown", []string{"-q", "42"}, 0, "unknown\n", ""},
		{"quiet_known_not_unknown", []string{"-q", "127"}, 0, "command_not_found\n", ""},
		{"json_unknown", []string{"--json", "42"}, 0, json42, ""},
		{"json_min_int32", []string{"--json", "-2147483648"}, 0, jsonMin, ""},
		{"json_empty", []string{"--json", ""}, 3, jsonEmpty, "exitx: 错误：状态码为空\n"},
		{"json_blank", []string{"--json", "   "}, 3, jsonEmpty, "exitx: 错误：状态码为空\n"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			stdout, stderr, exit := runCLI(c.args...)
			assertNoCanary(t, stdout, stderr)
			if exit != c.exit {
				t.Fatalf("exit=%d 期望 %d\nstdout=%q\nstderr=%q", exit, c.exit, stdout, stderr)
			}
			if stdout != c.stdout {
				t.Fatalf("stdout 字节不符\n got: %q\nwant: %q", stdout, c.stdout)
			}
			if stderr != c.stderr {
				t.Fatalf("stderr 字节不符\n got: %q\nwant: %q", stderr, c.stderr)
			}
			if strings.Contains(stdout, "\r") || strings.Contains(stderr, "\r") {
				t.Fatal("输出应使用 LF")
			}
		})
	}
}

func TestCLIJSONQuietStillEnvelope(t *testing.T) {
	stdout, stderr, exit := runCLI("--json", "-q", "42")
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%q", exit, stderr)
	}
	if stdout == "unknown\n" || !strings.HasPrefix(stdout, "{") {
		t.Fatalf("stdout 应是 JSON envelope：%q", stdout)
	}
	if strings.Contains(stderr, "unknown") {
		t.Fatalf("stderr=%q", stderr)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Error != nil || env.Result == nil || len(env.Result.Matches) != 0 {
		t.Fatalf("%+v", env)
	}
}

func TestCLIBoundaryValues(t *testing.T) {
	cases := []struct {
		in       string
		unsigned uint32
		signed   int32
		hex      string
	}{
		{"2147483647", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"0x7FFFFFFF", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"2147483648", 2147483648, -2147483648, "0x80000000"},
		{"0x80000000", 2147483648, -2147483648, "0x80000000"},
		{"-2147483648", 2147483648, -2147483648, "0x80000000"},
		{"4294967295", 4294967295, -1, "0xFFFFFFFF"},
		{"0xFFFFFFFF", 4294967295, -1, "0xFFFFFFFF"},
		{"0Xffffffff", 4294967295, -1, "0xFFFFFFFF"},
		{"-1", 4294967295, -1, "0xFFFFFFFF"},
		{"0x0000002A", 42, 42, "0x2A"},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			stdout, stderr, exit := runCLI("--json", c.in)
			assertNoCanary(t, stdout, stderr)
			if exit != core.ExitOK {
				t.Fatalf("exit=%d stderr=%q stdout=%s", exit, stderr, stdout)
			}
			if stderr != "" {
				t.Fatalf("成功时 stderr 应空：%q", stderr)
			}
			env := decodeEnv(t, stdout)
			if !env.OK || env.Error != nil || env.Command != core.CommandName || env.Result == nil {
				t.Fatalf("%+v", env)
			}
			if env.Result.Argv != nil || env.Result.Code != nil {
				t.Fatalf("平坦解释不应含 argv/code：%+v", env.Result)
			}
			if env.Result.Value.Unsigned != c.unsigned || env.Result.Value.Signed != c.signed || env.Result.Value.Hex != c.hex {
				t.Fatalf("value=%+v", env.Result.Value)
			}
			if uint32(env.Result.Value.Signed) != env.Result.Value.Unsigned {
				t.Fatalf("位模式不一致 signed=%d unsigned=%d", env.Result.Value.Signed, env.Result.Value.Unsigned)
			}
			if len(env.Result.Matches) != 0 {
				t.Fatalf("这些边界码不在常见表：%+v", env.Result.Matches)
			}
		})
	}
}

func TestCLIInvalidLiteralsAreInputErrors(t *testing.T) {
	t.Setenv(canaryEnv, canaryVal)
	cases := []struct {
		in  string
		msg string
	}{
		{"foo", "foo: 无法解析为十进制或 0x 十六进制状态码"},
		{"12a", "12a: 无法解析为十进制或 0x 十六进制状态码"},
		{"0x", "0x: 无法解析为十进制或 0x 十六进制状态码"},
		{"0X", "0X: 无法解析为十进制或 0x 十六进制状态码"},
		{"0xG", "0xG: 无法解析为十进制或 0x 十六进制状态码"},
		{"0x100000000", "0x100000000: 无法解析为十进制或 0x 十六进制状态码"},
		{"4294967296", "4294967296: 无法解析为十进制或 0x 十六进制状态码"},
		{"-2147483649", "-2147483649: 无法解析为十进制或 0x 十六进制状态码"},
		{"1.5", "1.5: 无法解析为十进制或 0x 十六进制状态码"},
		{"++1", "++1: 无法解析为十进制或 0x 十六进制状态码"},
		{"C0000005", "C0000005: 无法解析为十进制或 0x 十六进制状态码"},
		{"十二", "十二: 无法解析为十进制或 0x 十六进制状态码"},
		{"1\x00", "1\x00: 无法解析为十进制或 0x 十六进制状态码"},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			stdout, stderr, exit := runCLI("--json", c.in)
			assertNoCanary(t, stdout, stderr)
			if exit != core.ExitInvalidInput {
				t.Fatalf("exit=%d 期望 3\nstdout=%s\nstderr=%q", exit, stdout, stderr)
			}
			if stderr != "exitx: 错误："+c.msg+"\n" {
				t.Fatalf("stderr=%q", stderr)
			}
			if strings.HasPrefix(stdout, "exitx:") {
				t.Fatalf("错误正文不应写进 stdout 前缀：%q", stdout)
			}
			env := decodeEnv(t, stdout)
			if env.OK || env.Result != nil || env.Command != core.CommandName || env.Error == nil {
				t.Fatalf("%+v", env)
			}
			if env.Error.Code != core.CodeInvalidInput || env.Error.Message != c.msg {
				t.Fatalf("error=%+v", env.Error)
			}
		})
	}
}

func TestMissingCodeIsUsageNotInvalid(t *testing.T) {
	stdout, stderr, exit := runCLI("--json")
	if exit != core.ExitUsage {
		t.Fatalf("缺参数应是 2，得到 %d stdout=%s stderr=%q", exit, stdout, stderr)
	}
	env := decodeEnv(t, stdout)
	if env.OK || env.Error == nil || env.Error.Code != core.CodeUsageError || env.Result != nil {
		t.Fatalf("%+v", env)
	}
	if strings.Contains(stdout, "unknown") || strings.Contains(stderr, "unknown") {
		t.Fatal("缺参数不是 unknown")
	}
}

func decodeEnv(t *testing.T, stdout string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatalf("stdout 不是 JSON：%v\n%s", err, stdout)
	}
	return env
}

func assertNoCanary(t *testing.T, stdout, stderr string) {
	t.Helper()
	if strings.Contains(stdout, canaryVal) || strings.Contains(stderr, canaryVal) {
		t.Fatalf("输出泄漏了无关环境变量\nstdout=%q\nstderr=%q", stdout, stderr)
	}
}
