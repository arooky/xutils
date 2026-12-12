package cli

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"
)

// TestReleaseArtifact 仅消费外部指定产物，不自行构建或回退到测试内程序。
// 完整module门禁中的有意跳过，必须另以指定dist和helper的专属调用补验。
func TestReleaseArtifact(t *testing.T) {
	bin := os.Getenv("EXITX_TEST_BINARY")
	if bin == "" {
		t.Skip("专属Release验收需显式设置EXITX_TEST_BINARY与EXITX_TEST_HELPER；不把内部构建当dist")
	}
	helper := os.Getenv("EXITX_TEST_HELPER")
	for _, path := range []string{bin, helper} {
		if !filepath.IsAbs(path) {
			t.Fatalf("产物必须为绝对路径：%q", path)
		}
		body, err := os.ReadFile(path)
		if err != nil {
			t.Fatal(err)
		}
		t.Logf("平台=%s/%s 产物=%s SHA256=%x", runtime.GOOS, runtime.GOARCH, path, sha256.Sum256(body))
	}
	invoke := func(t *testing.T, last *string, stdin string, args ...string) (string, string, int) {
		t.Helper()
		ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, bin, args...)
		// 只继承启动自建进程所需变量；LASTEXITCODE始终由本测试显式构造。
		for _, key := range []string{"PATH", "SystemRoot", "WINDIR", "COMSPEC", "PATHEXT", "TEMP", "TMP", "TMPDIR"} {
			if value, ok := os.LookupEnv(key); ok {
				cmd.Env = append(cmd.Env, key+"="+value)
			}
		}
		cmd.Env = append(cmd.Env, "NO_COLOR=1", "ERRORLEVEL=99", "EXITX_SYNTHETIC_CANARY=private-test-canary")
		if last != nil {
			cmd.Env = append(cmd.Env, "LASTEXITCODE="+*last)
		}
		cmd.Stdin = strings.NewReader(stdin)
		var out, errb bytes.Buffer
		cmd.Stdout, cmd.Stderr = &out, &errb
		err := cmd.Run()
		code := 0
		var ee *exec.ExitError
		if ctx.Err() != nil {
			t.Fatalf("产物超时：%q %v", args, ctx.Err())
		}
		if errors.As(err, &ee) {
			code = ee.ExitCode()
		} else if err != nil {
			t.Fatal(err)
		}
		if out.Len()+errb.Len() < 8192 {
			t.Logf("argv=%q exit=%d stdout=%q stderr=%q", args, code, out.String(), errb.String())
		} else {
			t.Logf("argv=%q exit=%d stdout_bytes=%d stderr_bytes=%d stderr_sha256=%x", args, code, out.Len(), errb.Len(), sha256.Sum256(errb.Bytes()))
		}
		if strings.Contains(out.String()+errb.String(), "private-test-canary") {
			t.Fatal("泄漏了无关合成环境")
		}
		if strings.Contains(out.String()+errb.String(), "\x1b[") {
			t.Fatal("非TTY/NO_COLOR输出含ANSI")
		}
		return out.String(), errb.String(), code
	}
	jsonResult := func(t *testing.T, last *string, want int, command, errorCode string, args ...string) map[string]any {
		t.Helper()
		out, _, code := invoke(t, last, "", append([]string{"--json"}, args...)...)
		if code != want {
			t.Fatalf("exit=%d 期望%d", code, want)
		}
		dec := json.NewDecoder(strings.NewReader(out))
		var env map[string]any
		if err := dec.Decode(&env); err != nil {
			t.Fatalf("JSON：%v", err)
		}
		var extra any
		if err := dec.Decode(&extra); err != io.EOF {
			t.Fatalf("stdout含额外内容：%v", err)
		}
		if len(env) != 6 || env["tool"] != "exitx" || env["version"] != "0.4.3" || env["command"] != command || env["ok"] != (want == 0) {
			t.Fatalf("envelope=%v", env)
		}
		if errorCode != "" {
			if env["result"] != nil {
				t.Fatal("错误result非null")
			}
			e, ok := env["error"].(map[string]any)
			if !ok || e["code"] != errorCode || e["message"] == "" {
				t.Fatalf("error=%v", env["error"])
			}
			return nil
		}
		if env["error"] != nil {
			t.Fatalf("error=%v", env["error"])
		}
		r, ok := env["result"].(map[string]any)
		if !ok {
			t.Fatal("缺少result")
		}
		if _, ok := r["matches"].([]any); !ok {
			t.Fatalf("matches应为数组：%v", r)
		}
		return r
	}
	checkValue := func(t *testing.T, r map[string]any, unsigned, signed float64, hex string) {
		t.Helper()
		v := r["value"].(map[string]any)
		if len(v) != 3 || v["unsigned"] != unsigned || v["signed"] != signed || v["hex"] != hex {
			t.Fatalf("value=%v", v)
		}
	}
	names := func(r map[string]any) []string {
		n := []string{}
		for _, item := range r["matches"].([]any) {
			n = append(n, item.(map[string]any)["name"].(string))
		}
		return n
	}
	t.Run("版本帮助", func(t *testing.T) {
		out, errb, code := invoke(t, nil, "", "--version")
		if code != 0 || out != "exitx 0.4.3\n" || errb != "" {
			t.Fatal("版本不符")
		}
		out, errb, code = invoke(t, nil, "", "--help")
		for _, phrase := range []string{"用法", "示例", "退出码", "exitx 127", "exitx --json 0xC0000005", "exitx --domain posix 1", "LASTEXITCODE=1 exitx last", "exitx last", "exitx run -- cmd /c exit 1", "exitx --json run -- cmd /c exit 1"} {
			if !strings.Contains(out, phrase) {
				t.Fatalf("帮助缺少%q", phrase)
			}
		}
		if code != 0 || errb != "" {
			t.Fatal("帮助失败")
		}
	})
	t.Run("字面量与双轨", func(t *testing.T) {
		cases := []struct {
			in   string
			u, s float64
			hex  string
		}{
			{"0", 0, 0, "0x0"}, {"0127", 127, 127, "0x7F"}, {"+1", 1, 1, "0x1"}, {"-0", 0, 0, "0x0"},
			{"2147483647", 2147483647, 2147483647, "0x7FFFFFFF"}, {"-2147483648", 2147483648, -2147483648, "0x80000000"},
			{"2147483648", 2147483648, -2147483648, "0x80000000"}, {"4294967295", 4294967295, -1, "0xFFFFFFFF"}, {"-1", 4294967295, -1, "0xFFFFFFFF"},
			{"0xFFFFFFFF", 4294967295, -1, "0xFFFFFFFF"}, {"0Xffffffff", 4294967295, -1, "0xFFFFFFFF"}, {"0x80000000", 2147483648, -2147483648, "0x80000000"},
			{"0xC0000005", 3221225477, -1073741819, "0xC0000005"}, {"-1073741819", 3221225477, -1073741819, "0xC0000005"},
			{"3221225477", 3221225477, -1073741819, "0xC0000005"}, {" \t42\r\n", 42, 42, "0x2A"},
		}
		for _, c := range cases {
			t.Run(c.in, func(t *testing.T) {
				r := jsonResult(t, nil, 0, "exitx", "", c.in)
				checkValue(t, r, c.u, c.s, c.hex)
				if len(r) != 3 || r["input"] != strings.TrimSpace(c.in) {
					t.Fatalf("result=%v", r)
				}
				out, errb, code := invoke(t, nil, "", c.in)
				if code != 0 || errb != "" || !strings.Contains(out, c.hex) || !strings.Contains(out, strconv.FormatInt(int64(c.s), 10)) {
					t.Fatal("人类轨值不符")
				}
				out, errb, code = invoke(t, nil, "", "-q", c.in)
				want := strings.Join(names(r), "\n")
				if want == "" {
					want = "unknown"
				}
				if code != 0 || errb != "" || out != want+"\n" {
					t.Fatalf("quiet=%q 期望%q", out, want)
				}
			})
		}
	})
	t.Run("非法与用法", func(t *testing.T) {
		for _, in := range []string{"", " \t\r\n", "0x", "0X", "0xG", "0x100000000", "4294967296", "-2147483649", "9223372036854775808", "1.5", "++1", "十二", "C0000005", "-"} {
			t.Run(fmt.Sprintf("输入_%q", in), func(t *testing.T) { jsonResult(t, nil, 3, "exitx", "invalid_input", in) })
		}
		for _, args := range [][]string{nil, {"1", "2"}, {"--bogus"}, {"--domain"}} {
			jsonResult(t, nil, 2, "exitx", "usage_error", args...)
		}
		jsonResult(t, nil, 2, "last", "usage_error", "last", "1")
		for _, args := range [][]string{{"run"}, {"run", "-1"}, {"run", "--"}, {"run", "extra", "--", helper}} {
			jsonResult(t, nil, 2, "run", "usage_error", args...)
		}
		for _, d := range []string{"", " ", "POSIX", "posix,win32", "sqlite", "hresult"} {
			jsonResult(t, nil, 3, "exitx", "invalid_input", "--domain", d, "1")
		}
	})
	t.Run("完整小表", func(t *testing.T) {
		catalog := map[string]string{
			"0": "success,ERROR_SUCCESS,STATUS_SUCCESS", "1": "general_error,ERROR_INVALID_FUNCTION", "2": "misuse_of_shell_builtin,ERROR_FILE_NOT_FOUND",
			"3": "ERROR_PATH_NOT_FOUND", "5": "ERROR_ACCESS_DENIED", "6": "ERROR_INVALID_HANDLE", "32": "ERROR_SHARING_VIOLATION", "87": "ERROR_INVALID_PARAMETER",
			"183": "ERROR_ALREADY_EXISTS", "267": "ERROR_DIRECTORY", "1223": "ERROR_CANCELLED", "9009": "CMD_COMMAND_NOT_FOUND",
			"124": "timeout", "126": "command_not_executable", "127": "command_not_found", "128": "invalid_exit_argument", "130": "SIGINT", "137": "SIGKILL", "139": "SIGSEGV", "143": "SIGTERM", "255": "out_of_range",
			"0xC0000001": "STATUS_UNSUCCESSFUL", "0xC0000005": "STATUS_ACCESS_VIOLATION", "0xC0000008": "STATUS_INVALID_HANDLE", "0xC0000017": "STATUS_NO_MEMORY", "0xC0000022": "STATUS_ACCESS_DENIED", "0xC0000034": "STATUS_OBJECT_NAME_NOT_FOUND", "0xC000013A": "STATUS_CONTROL_C_EXIT", "0xC0000135": "STATUS_DLL_NOT_FOUND", "0xC0000142": "STATUS_DLL_INIT_FAILED", "0xC0000409": "STATUS_STACK_BUFFER_OVERRUN", "0x80000003": "STATUS_BREAKPOINT", "0x80000004": "STATUS_SINGLE_STEP", "42": "", "256": "", "160": "",
		}
		for in, want := range catalog {
			t.Run(in, func(t *testing.T) {
				r := jsonResult(t, nil, 0, "exitx", "", in)
				if strings.Join(names(r), ",") != want {
					t.Fatalf("matches=%v 期望%s", r["matches"], want)
				}
			})
		}
		signals := []string{"SIGHUP", "SIGINT", "SIGQUIT", "SIGILL", "SIGTRAP", "SIGABRT", "SIGBUS", "SIGFPE", "SIGKILL", "SIGUSR1", "SIGSEGV", "SIGUSR2", "SIGPIPE", "SIGALRM", "SIGTERM", "SIGSTKFLT", "SIGCHLD", "SIGCONT", "SIGSTOP", "SIGTSTP", "SIGTTIN", "SIGTTOU", "SIGURG", "SIGXCPU", "SIGXFSZ", "SIGVTALRM", "SIGPROF", "SIGWINCH", "SIGIO", "SIGPWR", "SIGSYS"}
		for i, want := range signals {
			r := jsonResult(t, nil, 0, "exitx", "", strconv.Itoa(129+i))
			if strings.Join(names(r), ",") != want {
				t.Fatalf("字面128+n解释不符：%v", r)
			}
		}
	})
	t.Run("域过滤组合", func(t *testing.T) {
		domains := []string{"posix", "win32", "ntstatus", "errno"}
		for mask := 1; mask < 16; mask++ {
			t.Run(strconv.Itoa(mask), func(t *testing.T) {
				args := []string{}
				// 逆序并重复，结果仍须按稳定域序。
				for i := 3; i >= 0; i-- {
					if mask&(1<<i) != 0 {
						args = append(args, "--domain", domains[i], "--domain", domains[i])
					}
				}
				r := jsonResult(t, nil, 0, "exitx", "", append(args, "0")...)
				got := []string{}
				for _, m := range r["matches"].([]any) {
					got = append(got, m.(map[string]any)["domain"].(string))
				}
				want := []string{}
				for i := 0; i < 3; i++ {
					if mask&(1<<i) != 0 {
						want = append(want, domains[i])
					}
				}
				if !reflect.DeepEqual(got, want) {
					t.Fatalf("域序%v 期望%v", got, want)
				}
			})
		}
		out, errb, code := invoke(t, nil, "", "-q", "-vv", "--domain", "errno", "0")
		if code != 0 || out != "unknown\n" || errb != "" {
			t.Fatal("quiet优先/合法空域失败")
		}
		out, errb, code = invoke(t, nil, "", "-vv", "--no-color", "--domain", "posix", "1")
		if code != 0 || !strings.Contains(errb, "matches=1") || !strings.Contains(errb, "posix general_error") || strings.Contains(out, "ERROR_INVALID_FUNCTION") {
			t.Fatal("verbose非同源")
		}
	})
	t.Run("last隔离环境", func(t *testing.T) {
		jsonResult(t, nil, 3, "last", "no_last", "last")
		for _, last := range []string{"", " ", "foo", "0x1", "1.5", "4294967296", "-2147483649"} {
			jsonResult(t, &last, 3, "last", "no_last", "last")
		}
		for _, last := range []string{"1", "0", "-1", "0127", "-2147483648", "2147483647", "4294967295", " \t1\r\n"} {
			r := jsonResult(t, &last, 0, "last", "", "last")
			flat := jsonResult(t, nil, 0, "exitx", "", strings.TrimSpace(last))
			if !reflect.DeepEqual(r, flat) {
				t.Fatalf("last与数字不同：%v/%v", r, flat)
			}
		}
		one := "1"
		r := jsonResult(t, &one, 0, "last", "", "--domain", "posix", "last")
		if strings.Join(names(r), ",") != "general_error" {
			t.Fatal("last域未过滤")
		}
	})
	t.Run("run真实进程与流", func(t *testing.T) {
		for _, child := range []string{"0", "1", "17", "255"} {
			r := jsonResult(t, nil, 0, "run", "", "run", "--", helper, "exit", child)
			n, _ := strconv.Atoi(child)
			if r["code"] != float64(n) || r["input"] != child {
				t.Fatalf("子码=%v", r)
			}
			flat := jsonResult(t, nil, 0, "exitx", "", child)
			if !reflect.DeepEqual(r["value"], flat["value"]) || !reflect.DeepEqual(r["matches"], flat["matches"]) {
				t.Fatal("run未复用解释模型")
			}
		}
		r := jsonResult(t, nil, 0, "run", "", "--domain", "posix", "run", "--", helper, "exit", "1")
		if strings.Join(names(r), ",") != "general_error" {
			t.Fatal("run域过滤失败")
		}
		jsonResult(t, nil, 0, "exitx", "", "-q", "-vv", "1")
		input := "你好\r\nsecond\n"
		out, errb, code := invoke(t, nil, input, "--json", "run", "--", helper, "stdin")
		if code != 0 || errb != input || !decodeEnv(t, out).OK {
			t.Fatal("子stdin未原样继承或stdout未转stderr")
		}
		want := []string{"a b", `say"hi"`, "你好😀", "", "café", "x&y|z>w", "line\nbreak", "trail ", "-1", `"`, `C:\空 格\尾\`, "--json"}
		args := append([]string{"--json", "run", "--", helper, "dump"}, want...)
		out, errb, code = invoke(t, nil, "", args...)
		if code != 0 {
			t.Fatal("dump退出失败")
		}
		env := decodeEnv(t, out)
		if env.Result == nil || env.Result.Code == nil || *env.Result.Code != 0 || !reflect.DeepEqual(env.Result.Argv, append([]string{helper, "dump"}, want...)) {
			t.Fatal("父argv不符")
		}
		for _, prefix := range []string{"STDOUT:", "STDERR:"} {
			d := decodeChildDump(t, errb, prefix)
			if !reflect.DeepEqual(d.Args, want) {
				t.Fatalf("子argv不符：%q", d.Args)
			}
		}
		for _, flags := range [][]string{{}, {"-q"}, {"--json"}} {
			out, errb, code = invoke(t, nil, "", append(flags, "run", "--", helper, "flood", "17")...)
			if code != 0 || strings.Count(errb, "S") < 256*1024 || strings.Count(errb, "E") < 256*1024 || !strings.Contains(errb, "MARKER-STDOUT") || !strings.Contains(errb, "MARKER-STDERR") || strings.Contains(out, "MARKER") {
				t.Fatal("双流丢失或污染结果")
			}
			if reflect.DeepEqual(flags, []string{"-q"}) && out != "unknown\n" {
				t.Fatal("run quiet未知码")
			}
		}
		jsonResult(t, nil, 4, "run", "command_not_found", "run", "--", filepath.Join(t.TempDir(), "missing.exe"))
		bogus := filepath.Join(t.TempDir(), "bogus.exe")
		if err := os.WriteFile(bogus, []byte("not an executable\n"), 0755); err != nil {
			t.Fatal(err)
		}
		jsonResult(t, nil, 1, "run", "spawn_failed", "run", "--", bogus)
		if runtime.GOOS == "windows" {
			for _, c := range []struct {
				arg  string
				u, s float64
				hex  string
			}{{"-1073741819", 3221225477, -1073741819, "0xC0000005"}, {"-1", 4294967295, -1, "0xFFFFFFFF"}} {
				r := jsonResult(t, nil, 0, "run", "", "run", "--", helper, "exit", c.arg)
				checkValue(t, r, c.u, c.s, c.hex)
				if r["code"] != c.u || r["input"] != strconv.FormatInt(int64(c.u), 10) {
					t.Fatal("Windows零扩展原码丢失")
				}
			}
		} else {
			t.Log("Unix只定义正常退出的8位子码；Windows高位真实spawn在Windows验收，Unix信号不扩大契约")
		}
	})
	t.Run("七帮助例", func(t *testing.T) {
		one := "1"
		for i, c := range []struct {
			args     []string
			last     *string
			code     int
			contains string
		}{
			{[]string{"127"}, nil, 0, "command_not_found"}, {[]string{"--json", "0xC0000005"}, nil, 0, "STATUS_ACCESS_VIOLATION"},
			{[]string{"--domain", "posix", "1"}, nil, 0, "general_error"}, {[]string{"last"}, &one, 0, "ERROR_INVALID_FUNCTION"}, {[]string{"last"}, nil, 3, ""},
		} {
			t.Run(strconv.Itoa(i+1), func(t *testing.T) {
				out, errb, code := invoke(t, c.last, "", c.args...)
				if code != c.code || !strings.Contains(out, c.contains) || (c.code == 3 && !strings.Contains(errb, "LASTEXITCODE")) {
					t.Fatal("帮助例失败")
				}
			})
		}
		argv := []string{"cmd", "/c", "exit", "1"}
		if runtime.GOOS != "windows" {
			argv = []string{helper, "exit", "1"}
			t.Log("例6/7用自建helper exit 1等价替代Windows cmd，未声称在Linux执行cmd")
		}
		out, errb, code := invoke(t, nil, "", append([]string{"run", "--"}, argv...)...)
		if code != 0 || errb != "" || !strings.Contains(out, "退出码：1") || !strings.Contains(out, "general_error") {
			t.Fatal("帮助例6失败")
		}
		r := jsonResult(t, nil, 0, "run", "", append([]string{"run", "--"}, argv...)...)
		if r["code"] != float64(1) {
			t.Fatal("帮助例7失败")
		}
	})
}
