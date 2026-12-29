package cli

import (
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

func TestStdinTwoURLsHumanBlocks(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttps://example.org/\n"), "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
	}
	if strings.TrimSpace(errb) != "" {
		t.Errorf("stderr 应空：%q", errb)
	}
	if !strings.Contains(out, "host: example.com") || !strings.Contains(out, "host: example.org") {
		t.Fatalf("应两块：%q", out)
	}
	com := strings.Index(out, "host: example.com")
	org := strings.Index(out, "host: example.org")
	mid := out[com:org]
	if !strings.Contains(mid, "\n\n") {
		t.Fatalf("块间应空一行：%q", out)
	}
}

func TestStdinQuietNormalizedLines(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttps://example.org/\n"), "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	got := strings.TrimSpace(out)
	want := "https://example.com/\nhttps://example.org/"
	if got != want {
		t.Fatalf("quiet stdout=%q 期望 %q", got, want)
	}
}

func TestStdinJSONLTwoEnvelopes(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttps://example.org/\n"), "--json", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if strings.Contains(strings.TrimSpace(out), "\n  ") {
		t.Errorf("JSONL 应为 compact：%s", out)
	}
	if strings.HasPrefix(strings.TrimSpace(out), "[") {
		t.Fatalf("禁止数组：%s", out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("行数=%d %s", len(envs), out)
	}
	if strings.Count(out, `"tool"`) != 2 {
		t.Errorf("应两个完整 envelope：%s", out)
	}
	r0 := parseResult(t, envs[0])
	r1 := parseResult(t, envs[1])
	if r0.Host != "example.com" || r1.Host != "example.org" {
		t.Fatalf("hosts=%+v %+v", r0, r1)
	}
	if r0.HostUnicode == nil || *r0.HostUnicode != "example.com" {
		t.Fatalf("不得第二套字段，host_unicode 仍在：%+v", r0)
	}
}

func TestStdinSkipEmptyLines(t *testing.T) {
	out, _, exit := runCLIStdin(strings.NewReader("\n\r\n  \nhttps://example.com/\n\n"), "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d", exit)
	}
	if strings.TrimSpace(out) != "https://example.com/" {
		t.Fatalf("空行应跳过：%q", out)
	}
}

func TestStdinEmptyExitsZero(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader(""), "-")
	if exit != core.ExitOK {
		t.Fatalf("空 stdin exit=%d err=%q", exit, errb)
	}
	if out != "" {
		t.Errorf("空 stdin 应无输出：%q", out)
	}

	out, _, exit = runCLIStdin(strings.NewReader("\n\n  \n"), "--json", "-")
	if exit != core.ExitOK {
		t.Fatalf("仅空行 exit=%d", exit)
	}
	if strings.TrimSpace(out) != "" {
		t.Errorf("仅空行 JSONL 应无输出：%q", out)
	}
}

func TestStdinOneInvalidTakesMaxExit(t *testing.T) {
	in := strings.NewReader("https://example.com/\nhttp://[\nhttps://example.org/\n")
	out, errb, exit := runCLIStdin(in, "-q", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("应取各行最大 3，得到 %d err=%q out=%q", exit, errb, out)
	}
	if !strings.Contains(errb, "无法解析") {
		t.Errorf("失败行应写 stderr：%q", errb)
	}
	got := strings.TrimSpace(out)
	if !strings.Contains(got, "https://example.com/") || !strings.Contains(got, "https://example.org/") {
		t.Fatalf("成功行仍应输出：%q", got)
	}
	if strings.Contains(out, "http://[") {
		t.Fatalf("失败行不应写 stdout：%q", out)
	}

	jout, _, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttp://[\n"), "--json", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("json 应 3，得到 %d %s", exit, jout)
	}
	envs := decodeJSONL(t, jout)
	if len(envs) != 2 {
		t.Fatalf("应两行 envelope：%s", jout)
	}
	if !envs[0].OK || envs[1].OK {
		t.Fatalf("第二行 ok=false：%+v %+v", envs[0], envs[1])
	}
	if envs[1].Result != nil || envs[1].Error == nil || envs[1].Error.Code != core.CodeInvalidInput {
		t.Fatalf("失败行 envelope=%+v", envs[1])
	}
	if envs[0].Version != "0.12.0" || envs[1].Version != "0.12.0" {
		t.Fatalf("version=%s %s", envs[0].Version, envs[1].Version)
	}
}

func TestStdinMixedDoesNotRead(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\n"), "-", "extra")
	if exit != core.ExitUsage {
		t.Fatalf("混用应 2，得到 %d out=%q err=%q", exit, out, errb)
	}
	if !strings.Contains(errb, "不能与其他位置参数混用") {
		t.Errorf("stderr=%q", errb)
	}
	if strings.Contains(out, "example.com") {
		t.Errorf("混用不应解析 stdin：%q", out)
	}
}

func TestEncodeDashIsLiteral(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\n"), "encode", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "-" {
		t.Fatalf("encode - 应按字面，得到 %q", out)
	}

	out, errb, exit = runCLIStdin(strings.NewReader("https://example.com/\n"), "join", "-", "../x")
	if exit != core.ExitOK {
		t.Fatalf("join 字面 - exit=%d err=%q", exit, errb)
	}
	if strings.Contains(out, "example.com") {
		t.Fatalf("join 不应读 stdin：%q", out)
	}
}

func TestStdinBOMAndCRLF(t *testing.T) {
	in := "\uFEFFhttps://example.com/\r\nhttps://example.org/\r\n"
	out, errb, exit := runCLIStdin(strings.NewReader(in), "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	got := strings.TrimSpace(out)
	want := "https://example.com/\nhttps://example.org/"
	if got != want {
		t.Fatalf("BOM/CRLF stdout=%q", got)
	}
}

func TestStdinNormalizeQuiet(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com:443/a\n"), "--normalize", "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "https://example.com/a" {
		t.Fatalf("stdin --normalize：%q", out)
	}
}

func TestStdinDashHelpers(t *testing.T) {
	if !stdinDash([]string{"-"}) {
		t.Error("单独 - 应为 stdin")
	}
	if stdinDash([]string{"-", "a"}) || stdinDash([]string{"https://example.com/"}) || stdinDash(nil) {
		t.Error("非单独 - 不应判定为 stdin")
	}
	if !stdinMixed([]string{"-", "a"}) || !stdinMixed([]string{"a", "-"}) || !stdinMixed([]string{"-", "-"}) {
		t.Error("混用应检出")
	}
	if stdinMixed([]string{"-"}) || stdinMixed([]string{"a"}) {
		t.Error("单独 - 或无 - 不是混用")
	}
}

func TestStdinJSONLEachLineCompleteObject(t *testing.T) {
	out, _, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttp://[\n"), "--json", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d %s", exit, out)
	}
	for i, line := range strings.Split(strings.TrimSpace(out), "\n") {
		var raw map[string]any
		if err := json.Unmarshal([]byte(line), &raw); err != nil {
			t.Fatalf("行 %d 不是完整 JSON：%v %s", i, err, line)
		}
		for _, k := range []string{"tool", "version", "command", "ok", "result", "error"} {
			if _, ok := raw[k]; !ok {
				t.Errorf("行 %d 缺字段 %s：%s", i, k, line)
			}
		}
	}
}

func TestStdinSetFlagHumanHrefs(t *testing.T) {
	out, errb, exit := runCLIStdin(
		strings.NewReader("https://example.com/\nhttps://example.org/search?q=old\n"),
		"-", "--set", "a=1",
	)
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
	}
	got := strings.TrimSpace(out)
	want := "https://example.com/?a=1\nhttps://example.org/search?q=old&a=1"
	if got != want {
		t.Fatalf("stdin --set href 行：%q 期望 %q", got, want)
	}
}

func TestStdinSetFlagJSONL(t *testing.T) {
	out, errb, exit := runCLIStdin(
		strings.NewReader("https://example.com/\nhttps://example.org/\n"),
		"--json", "-", "--set", "k=v",
	)
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if strings.HasPrefix(strings.TrimSpace(out), "[") {
		t.Fatalf("禁止数组：%s", out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("行数=%d %s", len(envs), out)
	}
	for i, env := range envs {
		if !env.OK || env.Command != core.CommandSet || env.Version != core.Version {
			t.Fatalf("envelope[%d]=%+v", i, env)
		}
		s := setResult(t, env)
		if !strings.Contains(s.Href, "k=v") {
			t.Fatalf("href[%d]=%q", i, s.Href)
		}
	}
	if envs[0].Result == nil || setResult(t, envs[0]).Href != "https://example.com/?k=v" {
		t.Fatalf("第一行 href：%s", out)
	}
}

func TestStdinSetFlagInvalidLineJSONL(t *testing.T) {
	out, _, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttp://[\n"), "--json", "-", "--set", "a=1")
	if exit != core.ExitInvalidInput {
		t.Fatalf("应 3，得到 %d %s", exit, out)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 {
		t.Fatalf("应两行：%s", out)
	}
	if !envs[0].OK || envs[0].Command != core.CommandSet {
		t.Fatalf("成功行=%+v", envs[0])
	}
	if envs[1].OK || envs[1].Command != core.CommandSet || envs[1].Error == nil || envs[1].Error.Code != core.CodeInvalidInput {
		t.Fatalf("失败行=%+v", envs[1])
	}
}

func TestStdinLFCRLFAndNoTrailingNewline(t *testing.T) {
	in := "https://example.com/\nhttps://example.org/\r\nhttps://example.net"
	out, errb, exit := runCLIStdin(strings.NewReader(in), "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, errb)
	}
	got := strings.TrimSpace(out)
	want := "https://example.com/\nhttps://example.org/\nhttps://example.net"
	if got != want {
		t.Fatalf("stdout=%q", got)
	}

	jout, _, exit := runCLIStdin(strings.NewReader("https://example.com/\nhttp://["), "--json", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("exit=%d %s", exit, jout)
	}
	envs := decodeJSONL(t, jout)
	if len(envs) != 2 || !envs[0].OK || envs[1].OK {
		t.Fatalf("最后一行无换行仍应各是完整 envelope：%+v", envs)
	}
	if envs[1].Error == nil || envs[1].Result != nil || envs[1].Command != core.CommandName {
		t.Fatalf("失败行=%+v", envs[1])
	}
}

func TestStdinLineTooLongIsIOErrorBeforeRows(t *testing.T) {
	too := strings.Repeat("a", maxStdinLine+1) + "\nhttps://example.com/\n"
	out, errb, exit := runCLIStdin(strings.NewReader(too), "--json", "-")
	if exit != core.ExitIO {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if strings.Contains(out, "example.com") {
		t.Fatalf("超长行不应开始逐行输出：%s", out)
	}
	env := decodeEnvelope(t, out)
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeIOError {
		t.Fatalf("envelope=%+v", env)
	}
	if !strings.Contains(env.Error.Message, "1 MiB") {
		t.Fatalf("message=%q", env.Error.Message)
	}

	prefix := "https://example.com/"
	okLine := prefix + strings.Repeat("a", maxStdinLine-len(prefix))
	if len(okLine) != maxStdinLine {
		t.Fatalf("边界长度=%d", len(okLine))
	}
	out, errb, exit = runCLIStdin(strings.NewReader(okLine), "-q", "-")
	if exit != core.ExitOK {
		t.Fatalf("恰好 1 MiB 应成功 exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) == "" {
		t.Fatal("恰好 1 MiB 应有 normalized")
	}
}

func TestDecodeAndSetDashAreLiteral(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://secret.example/\n"), "decode", "-")
	if exit != core.ExitOK || strings.TrimSpace(out) != "-" {
		t.Fatalf("decode - exit=%d out=%q err=%q", exit, out, errb)
	}
	if strings.Contains(out, "secret.example") {
		t.Fatalf("decode 不应读 stdin：%q", out)
	}

	out, errb, exit = runCLIStdin(strings.NewReader("https://secret.example/\n"), "set", "-", "a=1")
	if exit != core.ExitOK {
		t.Fatalf("set - exit=%d err=%q", exit, errb)
	}
	if strings.TrimSpace(out) != "-?a=1" || strings.Contains(out, "secret.example") {
		t.Fatalf("set - 应为字面量，得到 %q", out)
	}
}

func TestStdinSetFlagBadTokenDoesNotRead(t *testing.T) {
	out, errb, exit := runCLIStdin(strings.NewReader("https://example.com/\n"), "-", "--set", "novalue")
	if exit != core.ExitUsage {
		t.Fatalf("非法 --set 应 2，得到 %d out=%q err=%q", exit, out, errb)
	}
	if strings.Contains(out, "example.com") {
		t.Errorf("未读 stdin 不应有结果：%q", out)
	}
}
