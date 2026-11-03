package cli

import (
	"bytes"
	"flag"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
)

// 用法：go test ./internal/logx/cli/ -run TestFollowGolden -update
var updateGolden = flag.Bool("update", false, "重写 testdata/follow/*.golden")

const (
	growInit = "2026-11-03T08:00:00Z INFO service started\n" +
		"2026-11-03T08:00:01Z DEBUG connecting to db\n" +
		"2026-11-03T08:00:02Z ERROR connection refused\n" +
		"    at Worker.Run line 42\n" +
		"2026-11-03T08:00:03Z INFO retry scheduled\n" +
		"2026-11-03T08:00:04Z INFO idle\n"
	growR1 = "2026-11-03T08:00:05Z WARN pool low\n" +
		"2026-11-03T08:00:06Z ERROR connection refused again\n" +
		"2026-11-03T08:00:07Z INFO recovered\n"
	growR2 = "2026-11-03T08:00:08Z INFO tick\n" +
		"2026-11-03T08:00:09Z INFO done\n"
)

// steppedCtl 用假时钟驱动 follow：第 k 次 Sleep 前执行 steps[k]，idle 由 --idle-timeout 决定。
func steppedCtl(steps ...func()) core.FollowCtl {
	cur := time.Date(2026, 11, 3, 12, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	k := 0
	return core.FollowCtl{
		Poll: 10 * time.Millisecond,
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return cur
		},
		Sleep: func(d time.Duration) {
			runtime.Gosched()
			mu.Lock()
			defer mu.Unlock()
			if k < len(steps) {
				steps[k]()
			}
			k++
			cur = cur.Add(d)
		},
	}
}

func appendFile(t *testing.T, path, body string) func() {
	return func() {
		fh, err := os.OpenFile(path, os.O_APPEND|os.O_WRONLY, 0)
		if err != nil {
			t.Errorf("追加：%v", err)
			return
		}
		if _, err := fh.WriteString(body); err != nil {
			t.Errorf("追加：%v", err)
		}
		_ = fh.Close()
	}
}

func writeFile(t *testing.T, path, body string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

func crlf(s string) string { return strings.ReplaceAll(s, "\n", "\r\n") }

// crlfBOM 只用于文件开头：BOM 仅出现在首块，后续追加只换 CRLF。
func crlfBOM(s string) string { return "\xEF\xBB\xBF" + crlf(s) }

// normSep 只把目录用例的路径前缀（人类轨 `logs\`、JSON 轨转义后的 `logs\\`）统一为 `logs/`，不碰 message 里的其它反斜杠转义。
func normSep(s string) string {
	s = strings.ReplaceAll(s, `logs\\`, "logs/")
	return strings.ReplaceAll(s, `logs\`, "logs/")
}

func checkGolden(t *testing.T, pkgDir, name, got string) {
	t.Helper()
	p := filepath.Join(pkgDir, "testdata", "follow", name+".golden")
	if *updateGolden {
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte(got), 0o644); err != nil {
			t.Fatal(err)
		}
		return
	}
	want, err := os.ReadFile(p)
	if err != nil {
		t.Fatalf("读 golden %s：%v（可用 -update 生成）", name, err)
	}
	// 只归一 golden 侧：Windows autocrlf 检出会把 golden 改成 CRLF；输出侧保持原样，残留 \r 仍会失败
	if got != strings.ReplaceAll(string(want), "\r\n", "\n") {
		t.Fatalf("%s 与 golden 不一致\n--- got ---\n%s\n--- want ---\n%s", name, got, want)
	}
}

type followGoldenCase struct {
	name   string
	args   []string
	setup  func(t *testing.T) []func()
	stdin  func() io.Reader
	golden string // 为空时取 name；用于 CRLF/BOM 用例复用 LF 版 golden
}

func growSetup(head, tail func(string) string) func(t *testing.T) []func() {
	return func(t *testing.T) []func() {
		writeFile(t, "grow.log", head(growInit))
		return []func(){appendFile(t, "grow.log", tail(growR1)), appendFile(t, "grow.log", tail(growR2))}
	}
}

func dirSetup(t *testing.T) []func() {
	writeFile(t, filepath.Join("logs", "a.log"),
		"2026-11-03T08:00:00Z INFO a1\n2026-11-03T08:00:01Z ERROR a-hit\n2026-11-03T08:00:02Z INFO a3\n")
	writeFile(t, filepath.Join("logs", "b.log"),
		"2026-11-03T08:00:03Z INFO b1\n2026-11-03T08:00:04Z INFO b2\n")
	return []func(){func() {
		appendFile(t, filepath.Join("logs", "a.log"), "2026-11-03T08:00:05Z INFO a4\n")()
		appendFile(t, filepath.Join("logs", "b.log"), "2026-11-03T08:00:06Z ERROR b-hit\n2026-11-03T08:00:07Z INFO b4\n")()
	}}
}

// TestFollowGolden 冻结 -f 流式输出：无上下文与 v0.9 除版本外逐字一致；带上下文按 §2.2.5 输出 role。
func TestFollowGolden(t *testing.T) {
	pkgDir, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	lf := func(s string) string { return s }
	growStdin := func(convert func(string) string) func() io.Reader {
		return func() io.Reader { return strings.NewReader(convert(growInit + growR1 + growR2)) }
	}
	nc := []string{"-f", "--contains", "connection refused", "--idle-timeout", "500ms"}
	ctx1 := []string{"-f", "-C", "1", "--contains", "connection refused", "--idle-timeout", "500ms"}
	with := func(base []string, extra ...string) []string {
		return append(append([]string{}, base...), extra...)
	}

	cases := []followGoldenCase{
		{name: "file_nocontext_human", args: with(nc, "grow.log"), setup: growSetup(lf, lf)},
		{name: "file_nocontext_jsonl", args: with(nc, "--json", "grow.log"), setup: growSetup(lf, lf)},
		{name: "stdin_nocontext_human", args: with(nc, "-"), stdin: growStdin(lf)},
		{name: "stdin_nocontext_jsonl", args: with(nc, "--json", "-"), stdin: growStdin(lf)},
		{name: "file_context_human", args: with(ctx1, "grow.log"), setup: growSetup(lf, lf)},
		{name: "file_context_jsonl", args: with(ctx1, "--json", "grow.log"), setup: growSetup(lf, lf)},
		{name: "file_context_quiet", args: with(ctx1, "-q", "grow.log"), setup: growSetup(lf, lf)},
		{name: "file_context_human_crlf_bom", args: with(ctx1, "grow.log"), setup: growSetup(crlfBOM, crlf), golden: "file_context_human"},
		{name: "file_context_jsonl_crlf_bom", args: with(ctx1, "--json", "grow.log"), setup: growSetup(crlfBOM, crlf), golden: "file_context_jsonl"},
		{name: "file_context0_human", args: []string{"-f", "-C", "0", "--contains", "connection refused", "--idle-timeout", "500ms", "grow.log"}, setup: growSetup(lf, lf)},
		{name: "stdin_context_human", args: with(ctx1, "-"), stdin: growStdin(lf)},
		{name: "stdin_context_jsonl", args: with(ctx1, "--json", "-"), stdin: growStdin(lf)},
		{name: "stdin_context_human_crlf_bom", args: with(ctx1, "-"), stdin: growStdin(crlfBOM), golden: "stdin_context_human"},
		{name: "stdin_context_jsonl_crlf_bom", args: with(ctx1, "--json", "-"), stdin: growStdin(crlfBOM), golden: "stdin_context_jsonl"},
		{name: "dir_context_human", args: []string{"-f", "-C", "1", "--level", "error", "--idle-timeout", "500ms", "logs"}, setup: dirSetup},
		{name: "dir_context_jsonl", args: []string{"-f", "-C", "1", "--level", "error", "--idle-timeout", "500ms", "--json", "logs"}, setup: dirSetup},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			t.Chdir(t.TempDir())
			var steps []func()
			if c.setup != nil {
				steps = c.setup(t)
			}
			var in io.Reader = bytes.NewReader(nil)
			if c.stdin != nil {
				in = c.stdin()
			}
			out, errb, exit := runCLIWith(time.Now(), steppedCtl(steps...), in, c.args...)
			if exit != core.ExitOK || errb != "" {
				t.Fatalf("exit=%d err=%q out=%q", exit, errb, out)
			}
			name := c.golden
			if name == "" {
				name = c.name
			}
			if *updateGolden && c.golden != "" {
				return
			}
			checkGolden(t, pkgDir, name, normSep(out))
		})
	}
}
