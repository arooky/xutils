package cli

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/urlx/core"
)

// 只运行调用者指定的既有优化产物，不在测试里另行编译冒充发布验证。
func TestArtifactAcceptance(t *testing.T) {
	binary := os.Getenv("URLX_TEST_BINARY")
	if binary == "" {
		t.Skip("专属产物组须显式设置 URLX_TEST_BINARY；普通module门禁另跑本组")
	}
	if !filepath.IsAbs(binary) {
		t.Fatal("URLX_TEST_BINARY 必须是绝对路径")
	}
	before, err := os.ReadFile(binary)
	if err != nil {
		t.Fatal(err)
	}
	digest := sha256.Sum256(before)
	t.Logf("产物=%s SHA256=%x 验收SHA=%s", binary, digest, os.Getenv("URLX_ACCEPTANCE_SHA"))
	t.Cleanup(func() {
		after, err := os.ReadFile(binary)
		if err != nil || sha256.Sum256(after) != digest {
			t.Error("产物在验收中发生变化", err)
		}
	})

	runNumber := 0
	run := func(t *testing.T, args []string, stdin io.Reader, want int) (string, string) {
		t.Helper()
		ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, binary, args...)
		cmd.Stdin = stdin
		var out, errb bytes.Buffer
		cmd.Stdout = &out
		cmd.Stderr = &errb
		err := cmd.Run()
		code := 0
		if err != nil {
			if ee, ok := err.(*exec.ExitError); ok {
				code = ee.ExitCode()
			} else {
				t.Fatal(err)
			}
		}
		if dir := os.Getenv("URLX_EVIDENCE_DIR"); dir != "" {
			runNumber++
			name := sha256.Sum256([]byte(fmt.Sprint(runNumber) + t.Name() + fmt.Sprint(args)))
			if err := os.MkdirAll(dir, 0700); err != nil {
				t.Fatal(err)
			}
			prefix := filepath.Join(dir, hex.EncodeToString(name[:8]))
			if reader, ok := stdin.(*strings.Reader); ok {
				data := make([]byte, reader.Size())
				if _, err := reader.ReadAt(data, 0); err != nil && err != io.EOF {
					t.Fatal(err)
				}
				if err := os.WriteFile(prefix+".stdin", data, 0600); err != nil {
					t.Fatal(err)
				}
			}
			for suffix, data := range map[string][]byte{".stdout": out.Bytes(), ".stderr": errb.Bytes()} {
				if err := os.WriteFile(prefix+suffix, data, 0600); err != nil {
					t.Fatal(err)
				}
			}
			meta, _ := json.Marshal(map[string]any{"test": t.Name(), "binary": binary, "argv": args, "exit_code": code, "sha": os.Getenv("URLX_ACCEPTANCE_SHA"), "stdout_sha256": fmt.Sprintf("%x", sha256.Sum256(out.Bytes())), "stderr_sha256": fmt.Sprintf("%x", sha256.Sum256(errb.Bytes()))})
			if err := os.WriteFile(prefix+".json", meta, 0600); err != nil {
				t.Fatal(err)
			}
		}
		t.Logf("argv=%q exit=%d stdout_bytes=%d stderr_bytes=%d", args, code, out.Len(), errb.Len())
		if ctx.Err() != nil {
			t.Fatal("产物超时", ctx.Err())
		}
		if code != want {
			t.Fatalf("exit=%d want=%d stdout=%q stderr=%q", code, want, out.String(), errb.String())
		}
		if strings.Contains(out.String(), "\x1b[") || strings.Contains(errb.String(), "\x1b[") {
			t.Fatal("非TTY不应含ANSI")
		}
		return out.String(), errb.String()
	}
	envelope := func(t *testing.T, s, command string, ok bool) map[string]any {
		t.Helper()
		var e map[string]any
		if err := json.Unmarshal([]byte(s), &e); err != nil {
			t.Fatalf("非单个完整envelope：%v %q", err, s)
		}
		keys := map[string]bool{"tool": true, "version": true, "command": true, "ok": true, "result": true, "error": true}
		if len(e) != len(keys) {
			t.Fatalf("envelope字段=%v", e)
		}
		for k := range e {
			if !keys[k] {
				t.Fatalf("未知字段=%s", k)
			}
		}
		if e["tool"] != "urlx" || e["version"] != core.Version || e["command"] != command || e["ok"] != ok {
			t.Fatalf("envelope=%v", e)
		}
		if ok {
			if e["error"] != nil || e["result"] == nil {
				t.Fatal(e)
			}
			return e["result"].(map[string]any)
		}
		if e["result"] != nil || e["error"] == nil {
			t.Fatal(e)
		}
		return e["error"].(map[string]any)
	}
	fields := func(t *testing.T, r, want map[string]any) {
		t.Helper()
		for k, v := range want {
			if !reflect.DeepEqual(r[k], v) {
				t.Fatalf("%s=%#v want=%#v", k, r[k], v)
			}
		}
	}

	t.Run("版本帮助", func(t *testing.T) {
		s, e := run(t, []string{"--version"}, nil, 0)
		if s != "urlx "+core.Version+"\n" || e != "" {
			t.Fatal(s, e)
		}
		s, _ = run(t, []string{"--help"}, nil, 0)
		for _, v := range []string{"示例", "用法", "退出码", "--set", "--normalize", "urlx --completion bash\n"} {
			if !strings.Contains(s, v) {
				t.Fatal(v)
			}
		}
	})
	// 十二条帮助例的真实参数与载荷；Windows用Reader等价提供printf的同一字节流。
	examples := []struct {
		args              []string
		in, want, command string
	}{
		{[]string{"https://user@example.com:8443/api?a=1#result"}, "", "user: user", ""},
		{[]string{"--json", "https://example.com/search?q=xutils"}, "", "", "urlx"},
		{[]string{"encode", "中文 文件.txt"}, "", "%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt\n", ""},
		{[]string{"join", "https://example.com/api/", "../users"}, "", "https://example.com/users\n", ""},
		{[]string{"set", "https://example.com/search?q=old", "q=xutils"}, "", "https://example.com/search?q=xutils\n", ""},
		{[]string{"--json", "https://例子.com/"}, "", "", "urlx"},
		{[]string{"--normalize", "-q", "https://example.com:443/a"}, "", "https://example.com/a\n", ""},
		{[]string{"https://xn--fsqu00a.com/"}, "", "host: xn--fsqu00a.com (例子.com)", ""},
		{[]string{"-"}, "https://example.com/\nhttps://example.org/\n", "host: example.org", ""},
		{[]string{"--json", "-"}, "https://example.com/\nhttps://example.org/\n", "", "JSONL"},
		{[]string{"https://example.com/search?q=old", "--set", "q=xutils"}, "", "https://example.com/search?q=xutils\n", ""},
		{[]string{"--completion", "bash"}, "", "complete -F _urlx urlx\n", ""},
	}
	for i, ex := range examples {
		t.Run(fmt.Sprintf("帮助例%02d", i+1), func(t *testing.T) {
			s, e := run(t, ex.args, strings.NewReader(ex.in), 0)
			if e != "" {
				t.Fatal(e)
			}
			if ex.command == "JSONL" {
				lines := strings.Split(strings.TrimSuffix(s, "\n"), "\n")
				if len(lines) != 2 {
					t.Fatal(s)
				}
				for _, l := range lines {
					envelope(t, l, "urlx", true)
				}
			} else if ex.command != "" {
				r := envelope(t, s, ex.command, true)
				if i == 5 {
					fields(t, r, map[string]any{"host": "xn--fsqu00a.com", "host_unicode": "例子.com"})
				} else {
					fields(t, r, map[string]any{"host": "example.com", "path": "/search"})
				}
			} else if !strings.Contains(s, ex.want) {
				t.Fatalf("stdout=%q want含%q", s, ex.want)
			}
		})
	}

	parses := []struct {
		name, input string
		norm        bool
		want        map[string]any
	}{
		{"相对", "/a?x=1#f", false, map[string]any{"scheme": "", "host": "", "host_unicode": "", "path": "/a", "fragment": "f", "normalized": "/a?x=1#f"}},
		{"opaque", "mailto:a@b?x=1#f", false, map[string]any{"scheme": "mailto", "host": "", "opaque": "a@b", "path": "", "normalized": "mailto:a@b?x=1#f"}},
		{"空分量", "?#", false, map[string]any{"scheme": "", "path": "", "port": "", "raw_query": "", "fragment": "", "normalized": "?", "query": []any{}}},
		{"ASCII大小写", "https://Example.COM:/", true, map[string]any{"host": "Example.COM", "host_port": "Example.COM:", "normalized": "https://Example.COM:/"}},
		{"IDNA空端口", "https://例子.com:/", true, map[string]any{"host": "xn--fsqu00a.com", "host_port": "xn--fsqu00a.com:", "host_unicode": "例子.com", "port": "", "normalized": "https://xn--fsqu00a.com:/"}},
		{"IDNALookup", "https://ＦＯＯ。例子/", false, map[string]any{"host": "foo.xn--fsqu00a", "host_unicode": "foo.例子"}},
		{"ToUnicode失败", "https://xn--/", false, map[string]any{"host": "xn--", "host_unicode": nil}},
		{"IPv4", "http://127.0.0.1:80", true, map[string]any{"host": "127.0.0.1", "host_port": "127.0.0.1:80", "port": "80", "path": "", "normalized": "http://127.0.0.1"}},
		{"IPv6", "https://[::1]:443", true, map[string]any{"host": "::1", "host_port": "[::1]:443", "port": "443", "normalized": "https://[::1]"}},
		{"zone", "http://[fe80::1%25eth0]:80/", true, map[string]any{"host": "fe80::1%eth0", "host_unicode": "fe80::1%eth0", "normalized": "http://[fe80::1%25eth0]/"}},
		{"UnicodeZone", "http://[fe80::1%25中文]:80/", true, map[string]any{"host": "fe80::1%中文", "host_unicode": "fe80::1%中文", "normalized": "http://[fe80::1%25%E4%B8%AD%E6%96%87]/"}},
		{"zone非ALabel", "http://[fe80::1%25xn--bad-]:80/", true, map[string]any{"host_unicode": "fe80::1%xn--bad-", "normalized": "http://[fe80::1%25xn--bad-]/"}},
		{"保持点段", "HTTP://example.com:80/a/../b?z=2&a=1", true, map[string]any{"normalized": "http://example.com/a/../b?z=2&a=1", "port": "80"}},
		{"非默认", "https://example.com:80", true, map[string]any{"normalized": "https://example.com:80"}},
		{"默认不剥", "https://example.com:443", false, map[string]any{"normalized": "https://example.com:443"}},
		{"file仍为URI", "file:///C:/中文/a", false, map[string]any{"scheme": "file", "path": "/C:/中文/a", "host": ""}},
		{"相对编码动词", "./encode", false, map[string]any{"path": "./encode"}},
	}
	for _, tc := range parses {
		t.Run("parse/"+tc.name, func(t *testing.T) {
			args := []string{"--json", tc.input}
			if tc.norm {
				args = append(args, "--normalize")
			}
			s, e := run(t, args, nil, 0)
			if e != "" {
				t.Fatal(e)
			}
			r := envelope(t, s, "urlx", true)
			fields(t, r, tc.want)
			quietArgs := []string{"-q", tc.input}
			humanArgs := []string{tc.input}
			if tc.norm {
				quietArgs = append(quietArgs, "--normalize")
				humanArgs = append(humanArgs, "--normalize")
			}
			q, _ := run(t, quietArgs, nil, 0)
			if q != r["normalized"].(string)+"\n" {
				t.Fatal("quiet 与同源报告不同", q)
			}
			h, _ := run(t, humanArgs, nil, 0)
			for _, field := range []string{"scheme", "host", "port", "path"} {
				if !strings.Contains(h, field+": "+r[field].(string)) {
					t.Fatalf("human 缺少 %s：%q", field, h)
				}
			}
		})
	}
	t.Run("query方言与原文", func(t *testing.T) {
		raw := "/a?x=1&&flag&x=2&plus=a+b&p=%2b&bad=%zz&semi=a;b&eq=a=b&empty=&%61=old&utf=%E4%B8%AD&tail#f"
		s, _ := run(t, []string{"--json", raw}, nil, 0)
		r := envelope(t, s, "urlx", true)
		pairs := []any{}
		for _, p := range [][2]string{{"x", "1"}, {"flag", ""}, {"x", "2"}, {"plus", "a+b"}, {"p", "+"}, {"bad", "%zz"}, {"semi", "a;b"}, {"eq", "a=b"}, {"empty", ""}, {"a", "old"}, {"utf", "中"}, {"tail", ""}} {
			pairs = append(pairs, map[string]any{"key": p[0], "value": p[1]})
		}
		fields(t, r, map[string]any{"raw_query": strings.Split(strings.Split(raw, "?")[1], "#")[0], "query": pairs, "normalized": raw})
		assign := []string{"x=first", "new=1", "x= a+b&%2F,=中 ", "a=", "%61=literal"}
		want := "/a?x=%20a+b%26%252F%2C=%E4%B8%AD%20&flag&plus=a+b&p=%2b&bad=%zz&semi=a;b&eq=a=b&empty=&a=&utf=%E4%B8%AD&tail&new=1&%2561=literal#f"
		verb := append([]string{"--json", "set", raw}, assign...)
		parse := []string{"--json", raw}
		for _, p := range assign {
			parse = append(parse, "--set", p)
		}
		a, _ := run(t, verb, nil, 0)
		b, _ := run(t, parse, nil, 0)
		ar, br := envelope(t, a, "set", true), envelope(t, b, "set", true)
		if !reflect.DeepEqual(ar, br) {
			t.Fatal("parse --set 与动词set结果不相同")
		}
		fields(t, ar, map[string]any{"href": want})
		h, _ := run(t, verb[1:], nil, 0)
		if h != want+"\n" {
			t.Fatalf("human=%q", h)
		}
		q, _ := run(t, append([]string{"-q"}, parse[1:]...), nil, 0)
		if q != h {
			t.Fatal("quiet与human不同")
		}
	})

	codec := []struct {
		verb, in, want string
		code           int
	}{
		{"encode", " 中文 /+%&= ", "%20%E4%B8%AD%E6%96%87%20%2F+%25&=%20", 0},
		{"decode", "%E4%B8%AD%20a+b%2f", "中 a+b/", 0},
		{"decode", "%", "", 3}, {"decode", "%E", "", 3}, {"decode", "%ZZ", "", 3}, {"decode", "%00", "", 3}, {"encode", "", "", 3}, {"decode", "", "", 3},
	}
	for i, tc := range codec {
		t.Run(fmt.Sprintf("codec/%d", i), func(t *testing.T) {
			s, _ := run(t, []string{"--json", tc.verb, tc.in, "--normalize"}, nil, tc.code)
			r := envelope(t, s, tc.verb, tc.code == 0)
			if tc.code == 0 {
				fields(t, r, map[string]any{"input": tc.in, "output": tc.want})
				h, _ := run(t, []string{tc.verb, tc.in}, nil, 0)
				if h != tc.want+"\n" {
					t.Fatal(h)
				}
			} else {
				fields(t, r, map[string]any{"code": "invalid_input"})
			}
		})
	}
	t.Run("decode合法非UTF8字节", func(t *testing.T) {
		s, _ := run(t, []string{"decode", "%E6"}, nil, 0)
		if !bytes.Equal([]byte(s), []byte{0xe6, '\n'}) {
			t.Fatalf("bytes=%x", s)
		}
		bad, _ := run(t, []string{"--json", "decode", "%E6"}, nil, 0)
		fields(t, envelope(t, bad, "decode", true), map[string]any{
			"input": "%E6", "output": "�", "output_utf8": false, "output_hex": "e6",
		})
		good, _ := run(t, []string{"--json", "decode", "%EF%BF%BD"}, nil, 0)
		r := envelope(t, good, "decode", true)
		fields(t, r, map[string]any{"input": "%EF%BF%BD", "output": "�", "output_utf8": true})
		if _, exists := r["output_hex"]; exists {
			t.Fatalf("合法替换字符不应附带十六进制值 %s", good)
		}
	})
	joins := []struct{ base, ref, want string }{
		{"a/b/", "../c", "/a/c"}, {"mailto:a@b", "https://example.com", "https://example.com"}, {"https://例子.com:/a", "?q=1", "https://xn--fsqu00a.com:/a?q=1"}, {"https://x/a/", "//例子.com:443/b", "https://xn--fsqu00a.com/b"}, {"http://[fe80::1%25中文]:80/a/", "../b", "http://[fe80::1%25%E4%B8%AD%E6%96%87]/b"},
	}
	for i, tc := range joins {
		t.Run(fmt.Sprintf("join/%d", i), func(t *testing.T) {
			s, _ := run(t, []string{"--json", "join", tc.base, tc.ref, "--normalize"}, nil, 0)
			fields(t, envelope(t, s, "join", true), map[string]any{"resolved": tc.want})
			h, _ := run(t, []string{"join", tc.base, tc.ref, "--normalize"}, nil, 0)
			if h != tc.want+"\n" {
				t.Fatal(h)
			}
		})
	}
	t.Run("set特殊URI", func(t *testing.T) {
		for _, tc := range []struct{ in, want string }{{"mailto:a@b?x=1#f", "mailto:a@b?x=2#f"}, {"https://例子.com:/", "https://xn--fsqu00a.com:/?x=2"}, {"http://[fe80::1%25中文]:80/", "http://[fe80::1%25%E4%B8%AD%E6%96%87]/?x=2"}} {
			s, _ := run(t, []string{"--json", "set", tc.in, "x=2", "--normalize"}, nil, 0)
			fields(t, envelope(t, s, "set", true), map[string]any{"href": tc.want})
		}
	})

	invalid := []struct {
		args    []string
		command string
		code    int
	}{
		{[]string{"http://[fe80::1%25%E4%B8%AD%E6%96%87]:80/"}, "urlx", 3}, // net/url 方言拒绝转义后的非ASCII zone字节，不能照RFC扩写解析器。
		{[]string{}, "urlx", 2}, {[]string{"--unknown"}, "urlx", 2}, {[]string{"encode"}, "encode", 2}, {[]string{"decode"}, "decode", 2}, {[]string{"join", "a"}, "join", 2}, {[]string{"set", "a"}, "set", 2},
		{[]string{"encode", "a", "b"}, "encode", 2}, {[]string{"decode", "a", "b"}, "decode", 2}, {[]string{"join", "a", "b", "c"}, "join", 2}, {[]string{"a", "b"}, "urlx", 2},
		{[]string{"-", "extra"}, "urlx", 2}, {[]string{"extra", "-"}, "urlx", 2}, {[]string{"-", "-"}, "urlx", 2}, {[]string{"-", "--set", "bad"}, "set", 2}, {[]string{"-", "--set", "=x"}, "set", 2},
		{[]string{"set", "a", "bad"}, "set", 2}, {[]string{"set", "a", "=x"}, "set", 2}, {[]string{"a", "--set", "bad"}, "set", 2},
		{[]string{"encode", "a", "--set", "x=1"}, "encode", 2}, {[]string{"decode", "a", "--set", "x=1"}, "decode", 2}, {[]string{"join", "a", "b", "--set", "x=1"}, "join", 2}, {[]string{"set", "a", "x=1", "--set", "y=2"}, "set", 2},
		{[]string{""}, "urlx", 3}, {[]string{" \t "}, "urlx", 3}, {[]string{"http://["}, "urlx", 3}, {[]string{"/bad%ZZ"}, "urlx", 3}, {[]string{"/a#%"}, "urlx", 3}, {[]string{"http://x:abc/"}, "urlx", 3}, {[]string{"http://ex ample.com"}, "urlx", 3}, {[]string{"/a\u2003b"}, "urlx", 3}, {[]string{"https://\u200d.com/"}, "urlx", 3},
		{[]string{"join", "http://[", "a"}, "join", 3}, {[]string{"join", "https://x/", "https://\u200d.com/"}, "join", 3}, {[]string{"set", "http://[", "x=1"}, "set", 3}, {[]string{"https://\u200d.com/", "--set", "x=1"}, "set", 3},
	}
	for i, tc := range invalid {
		t.Run(fmt.Sprintf("错误/%02d", i), func(t *testing.T) {
			// 未就绪的原生管道，无数据也不EOF；参数错误若误读stdin会超时并失败。
			r, w, err := os.Pipe()
			if err != nil {
				t.Fatal(err)
			}
			defer r.Close()
			defer w.Close()
			s, e := run(t, append([]string{"--json"}, tc.args...), r, tc.code)
			if e == "" {
				t.Fatal("缺少stderr错误")
			}
			want := "invalid_input"
			if tc.code == 2 {
				want = "usage_error"
			}
			fields(t, envelope(t, s, tc.command, false), map[string]any{"code": want})
			h, he := run(t, tc.args, r, tc.code)
			if h != "" || he == "" {
				t.Fatalf("human错误流：out=%q err=%q", h, he)
			}
		})
	}
	t.Run("动词的dash是字面量", func(t *testing.T) {
		for _, tc := range []struct {
			args []string
			want string
		}{{[]string{"encode", "-"}, "-\n"}, {[]string{"decode", "-"}, "-\n"}, {[]string{"join", "-", "../x"}, "/x\n"}, {[]string{"join", "https://example.com/a/", "-"}, "https://example.com/a/-\n"}, {[]string{"set", "-", "a=1"}, "-?a=1\n"}} {
			r, w, e := os.Pipe()
			if e != nil {
				t.Fatal(e)
			}
			s, _ := run(t, tc.args, r, 0)
			r.Close()
			w.Close()
			if s != tc.want {
				t.Fatalf("%q want=%q", s, tc.want)
			}
		}
	})

	t.Run("stdin换行错误后继续", func(t *testing.T) {
		input := "\ufeffhttps://example.com:443/a\r\n\n  \r\nhttp://[\n/api?x=1&x=2"
		for _, set := range []bool{false, true} {
			args := []string{"--json", "-", "--normalize"}
			cmd := "urlx"
			if set {
				args = append(args, "--set", "x=a+b")
				cmd = "set"
			}
			s, e := run(t, args, strings.NewReader(input), 3)
			if !strings.Contains(e, "无法解析") {
				t.Fatal(e)
			}
			lines := strings.Split(strings.TrimSuffix(s, "\n"), "\n")
			if len(lines) != 3 {
				t.Fatal("JSONL行数", len(lines))
			}
			for i, line := range lines {
				r := envelope(t, line, cmd, i != 1)
				if i == 1 {
					fields(t, r, map[string]any{"code": "invalid_input"})
				} else if i == 0 {
					key, want := "normalized", "https://example.com/a"
					if set {
						key, want = "href", "https://example.com/a?x=a+b"
					}
					fields(t, r, map[string]any{key: want})
				}
			}
		}
		s, _ := run(t, []string{"-q", "-", "--normalize"}, strings.NewReader(input), 3)
		if s != "https://example.com/a\n/api?x=1&x=2\n" {
			t.Fatal(s)
		}
		s, _ = run(t, []string{"-", "--set", "x=a+b", "--normalize"}, strings.NewReader(input), 3)
		if s != "https://example.com/a?x=a+b\n/api?x=a+b\n" {
			t.Fatal(s)
		}
		s, _ = run(t, []string{"-"}, strings.NewReader("https://example.com/\nhttp://[\r\nhttps://example.org/"), 3)
		if strings.Count(s, "scheme: ") != 2 || !strings.Contains(s, "\n\nscheme: ") {
			t.Fatal(s)
		}
	})
	t.Run("stdin空流空行", func(t *testing.T) {
		for _, in := range []string{"", "\n\r\n \t\n", "\ufeff\r\n"} {
			for _, args := range [][]string{{"-"}, {"--json", "-"}, {"--json", "-", "--set", "a=1"}} {
				s, e := run(t, args, strings.NewReader(in), 0)
				if s != "" || e != "" {
					t.Fatal(s, e)
				}
			}
		}
	})
	t.Run("stdin字节边界", func(t *testing.T) {
		for _, n := range []int{1024*1024 - 1, 1024 * 1024, 1024*1024 + 1} {
			for _, end := range []string{"", "\n", "\r\n"} {
				for _, bom := range []string{"", "\ufeff"} {
					prefix := "https://example.com/"
					line := prefix + strings.Repeat("a", n-len(prefix))
					input := bom + line + end
					code := 0
					if n > 1024*1024 {
						code = 1
						input = "https://example.org/\n" + input
					}
					s, _ := run(t, []string{"--json", "-"}, strings.NewReader(input), code)
					if code == 0 {
						r := envelope(t, strings.TrimSuffix(s, "\n"), "urlx", true)
						fields(t, r, map[string]any{"input": line, "normalized": line})
						if strings.Count(s, "\n") != 1 {
							t.Fatal("必须单行JSONL")
						}
					} else {
						fields(t, envelope(t, s, "urlx", false), map[string]any{"code": "io_error"})
						if strings.Contains(s, "example.org") {
							t.Fatal("I/O失败前不应已输出成功行")
						}
					}
				}
			}
		}
	})

	t.Run("诊断脱敏结果保真", func(t *testing.T) {
		const a = "SYNTH_PASSWORD_A"
		const b = "SYNTH_PASSWORD_B"
		const c = "SYNTH_PASSWORD_C"
		u := "https://u:" + a + "@example.com"
		v := "//v:" + b + "@other"
		w := "https://w:" + c + "@third"
		for _, args := range [][]string{{"--json", u, v, w}, {"--json", "set", "https://x/", u + " " + v + " " + w}, {"--json", "decode", u + "/%ZZ " + v + " " + w}, {"--json", u + " value@x/ " + v + " " + w}} {
			code := 2
			if args[1] == "decode" || strings.Contains(args[1], " value") {
				code = 3
			}
			s, e := run(t, args, nil, code)
			if strings.Contains(s+e, a) || strings.Contains(s+e, b) || strings.Contains(s+e, c) {
				t.Fatal("多URL诊断泄漏", s, e)
			}
			if !strings.Contains(s, "***") {
				t.Fatal("没有遮蔽标记", s)
			}
		}
		for _, args := range [][]string{{"-v", u}, {"-vv", u + "/?q=1"}, {"-v", "join", u, v}, {"-v", "set", u, "x=1"}, {"-v", u, "--set", "x=1"}} {
			s, e := run(t, args, nil, 0)
			if strings.Contains(e, a) || strings.Contains(e, b) {
				t.Fatal(e)
			}
			if !strings.Contains(e, "***") {
				t.Fatal(e)
			}
			if hidden := len(args) == 2; hidden == (strings.Contains(s, a) || strings.Contains(s, b)) {
				t.Fatal("正常结果被错误删改", s)
			}
		}
		s, _ := run(t, []string{"--json", u}, nil, 0)
		fields(t, envelope(t, s, "urlx", true), map[string]any{"input": "https://u:***@example.com", "password": "***"})
		if strings.Contains(s, a) {
			t.Fatal("JSON 分解结果泄漏密码", s)
		}
		_, e := run(t, []string{"-q", "-vv", u}, nil, 0)
		if e != "" {
			t.Fatal("quiet未抑制进度", e)
		}
		_, e = run(t, []string{"--json", "-vv", u}, nil, 0)
		if e != "" {
			t.Fatal("JSON未抑制进度", e)
		}
	})
}
