package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

// 专项验收必须显式指向已构建的优化产物；普通全量测试则独立构建，避免依赖旧 dist。
func acceptanceBinary(t *testing.T) string {
	t.Helper()
	if path := os.Getenv("DRIFTX_ACCEPT_BINARY"); path != "" {
		path, err := filepath.Abs(path)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := os.Stat(path); err != nil {
			t.Fatal(err)
		}
		return path
	}
	path := filepath.Join(t.TempDir(), exeName("driftx"))
	cmd := exec.Command("go", "build", "-trimpath", "-ldflags=-s -w", "-o", path, "../../../cmd/driftx")
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("构建验收产物：%v\n%s", err, out)
	}
	return path
}

type acceptanceRun struct {
	out, err string
	code     int
}
type acceptanceHarness struct {
	t        *testing.T
	bin, dir string
	env      []string
}

func newAcceptance(t *testing.T) *acceptanceHarness {
	t.Helper()
	dir := t.TempDir()
	binDir := filepath.Join(dir, "bin")
	if err := os.Mkdir(binDir, 0o700); err != nil {
		t.Fatal(err)
	}
	return &acceptanceHarness{t: t, bin: acceptanceBinary(t), dir: dir, env: acceptanceEnv(binDir)}
}

// 独立准备子进程环境，避免在取消测试的哨兵存活窗口内再次构建实物。
func acceptanceEnv(binDir string) []string {
	child := []string{"PATH=" + binDir, "HOME=synthetic-home", "USER=synthetic-user", "DRIFTX_SYNTH_SET=合成值", "DRIFTX_SYNTH_EMPTY=", "NO_COLOR=1"}
	if runtime.GOOS == "windows" {
		child = append(child, "PATHEXT=.EXE")
		for _, name := range []string{"SYSTEMROOT", "WINDIR", "SYSTEMDRIVE"} {
			if value := os.Getenv(name); value != "" {
				child = append(child, name+"="+value)
			}
		}
	}
	return child
}

func (h *acceptanceHarness) write(name string, raw []byte) string {
	h.t.Helper()
	path := filepath.Join(h.dir, name)
	if err := os.WriteFile(path, raw, 0o600); err != nil {
		h.t.Fatal(err)
	}
	return path
}

func (h *acceptanceHarness) run(want int, args ...string) acceptanceRun {
	h.t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, h.bin, args...)
	cmd.Dir, cmd.Env = h.dir, slices.Clone(h.env)
	var out, errb bytes.Buffer
	cmd.Stdout, cmd.Stderr = &out, &errb
	err := cmd.Run()
	if ctx.Err() != nil {
		h.t.Fatalf("超时：%q", args)
	}
	code := 0
	if err != nil {
		if e, ok := err.(*exec.ExitError); ok {
			code = e.ExitCode()
		} else {
			h.t.Fatal(err)
		}
	}
	h.t.Logf("命令=%s %q cwd=%s 期望=%d 实际=%d", h.bin, args, h.dir, want, code)
	h.t.Logf("stdout=%q stderr=%q", out.String(), errb.String())
	if code != want {
		h.t.Fatalf("退出码=%d 期望=%d stdout=%s stderr=%s", code, want, out.String(), errb.String())
	}
	return acceptanceRun{out.String(), errb.String(), code}
}

func acceptanceJSON(t *testing.T, r acceptanceRun, code string) map[string]any {
	t.Helper()
	var envelope map[string]any
	if err := json.Unmarshal([]byte(r.out), &envelope); err != nil {
		t.Fatalf("JSON无效：%v\n%s", err, r.out)
	}
	if envelope["tool"] != "driftx" || envelope["version"] != core.Version || envelope["ok"] != (r.code == 0) {
		t.Fatalf("envelope=%v", envelope)
	}
	if code != "" {
		e, ok := envelope["error"].(map[string]any)
		if !ok || e["code"] != code {
			t.Fatalf("错误模型=%v，期望=%s", envelope, code)
		}
	}
	if strings.Contains(r.out, "\x1b[") {
		t.Fatal("JSON含颜色控制符")
	}
	return envelope
}

func (h *acceptanceHarness) document(name string) *core.Document {
	h.t.Helper()
	raw, err := os.ReadFile(filepath.Join(h.dir, name))
	if err != nil {
		h.t.Fatal(err)
	}
	var doc core.Document
	if err := json.Unmarshal(raw, &doc); err != nil {
		h.t.Fatal(err)
	}
	return &doc
}

func TestBinaryAcceptanceExamplesAndOutput(t *testing.T) {
	h := newAcceptance(t)
	if got := h.run(0, "--version").out; got != "driftx "+core.Version+"\n" {
		t.Fatal(got)
	}
	help := h.run(0, "--help").out
	for _, action := range []string{"snapshot", "diff", "check"} {
		help += h.run(0, action, "--help").out
	}
	h.write("extra.txt", []byte("# 合成工具\ngit\nCustom\nCustom\n"))
	h.write("vars.txt", []byte("DRIFTX_SYNTH_SET\nDRIFTX_SYNTH_EMPTY\nDRIFTX_SYNTH_UNSET\n"))
	examples := [][]string{
		{"snapshot", "env.json"}, {"diff", "before.json", "after.json"},
		{"snapshot", "--scope", "path", "env.json"}, {"diff", "--scope", "path", "before.json", "after.json"},
		{"snapshot", "--scope", "tools", "--probe-version", "env.json"},
		{"snapshot", "--scope", "tools", "--tools-file", "extra.txt", "env.json"},
		{"check", "env.json"}, {"check", "--scope", "path", "env.json"},
		{"check", "--scope", "tools", "--probe-version", "--tools-file", "extra.txt", "env.json"},
		{"snapshot", "--scope", "env", "--vars-file", "vars.txt", "env.json"},
		{"check", "--scope", "env", "--vars-file", "vars.txt", "env.json"},
		{"snapshot", "--scope", "env", "--env-state-only", "states.json"},
		{"diff", "--scope", "env", "--env-state-only", "before.json", "after.json"},
		{"check", "--scope", "env", "states.json"},
		{"check", "--use-snapshot-scope", "states.json"},
	}
	for i, args := range examples {
		t.Run(fmt.Sprintf("帮助示例%d", i+1), func(t *testing.T) {
			h := *h
			h.t = t
			if !strings.Contains(help, "driftx "+strings.Join(args, " ")) {
				t.Fatal("帮助示例不匹配")
			}
			// 每条帮助示例都从独立目录开始，同名快照不再可覆盖。
			h.dir = t.TempDir()
			h.write("extra.txt", []byte("# 合成工具\ngit\nCustom\nCustom\n"))
			h.write("vars.txt", []byte("DRIFTX_SYNTH_SET\nDRIFTX_SYNTH_EMPTY\nDRIFTX_SYNTH_UNSET\n"))
			if args[0] == "check" {
				snap := append([]string{"snapshot"}, args[1:]...)
				if args[1] == "--use-snapshot-scope" {
					snap = []string{"snapshot", "--scope", "env", "--env-state-only", "--vars-file", "vars.txt", "states.json"}
				} else if args[len(args)-1] == "states.json" {
					snap = append(snap, "--env-state-only")
				}
				h.run(0, snap...)
			}
			if args[0] == "diff" {
				h.run(0, "snapshot", "before.json")
				raw, err := os.ReadFile(filepath.Join(h.dir, "before.json"))
				if err != nil {
					t.Fatal(err)
				}
				h.write("after.json", raw)
			}
			h.run(0, args...)
		})
	}
	h.run(0, "snapshot", "--env-values", "--scope", "env", "--vars-file", "vars.txt", "env.json")
	doc := h.document("env.json")
	if doc.Schema != core.SnapshotSchema || len(doc.Env) != 19 {
		t.Fatalf("快照=%+v", doc)
	}
	for i, name := range core.EnvCatalog {
		if doc.Env[i].Name != name {
			t.Fatal("冻结顺序变化")
		}
	}
	if !doc.Env[16].Set || *doc.Env[16].Value != "合成值" || !doc.Env[17].Set || *doc.Env[17].Value != "" || doc.Env[18].Set || doc.Env[18].Value != nil {
		t.Fatal("设置/空值/未设置模型错误")
	}
	before, _ := os.ReadFile(filepath.Join(h.dir, "env.json"))
	for _, flags := range [][]string{nil, {"--json"}, {"-q"}, {"-v"}, {"-q", "-vv"}, {"--json", "-v"}, {"--no-color"}} {
		args := append(slices.Clone(flags), "check", "--scope", "env", "--vars-file", "vars.txt", "env.json")
		r := h.run(0, args...)
		if slices.Contains(flags, "--json") {
			acceptanceJSON(t, r, "")
		}
		if slices.Contains(flags, "-q") && (r.out != "" || r.err != "") {
			t.Fatal("quiet未抑制提示")
		}
		if strings.Contains(r.out+r.err, "\x1b[") {
			t.Fatal("无色输出含ANSI")
		}
	}
	if after, _ := os.ReadFile(filepath.Join(h.dir, "env.json")); !bytes.Equal(before, after) {
		t.Fatal("check改写基线")
	}
	if _, err := os.Stat(filepath.Join(h.dir, "current")); !os.IsNotExist(err) {
		t.Fatal("写入第二份快照")
	}
	h.env = append(h.env, "DRIFTX_SYNTH_UNSET=now-set")
	r := h.run(1, "--json", "check", "--scope", "env", "--vars-file", "vars.txt", "env.json")
	if acceptanceJSON(t, r, "not_identical")["result"] == nil {
		t.Fatal("差异缺完整结果")
	}
	q := h.run(1, "-q", "-v", "check", "--scope", "env", "--vars-file", "vars.txt", "env.json")
	if q.out != "env DRIFTX_SYNTH_UNSET\n" || q.err != "" {
		t.Fatalf("quiet=%+v", q)
	}
}

func TestBinaryAcceptanceVarsMatrix(t *testing.T) {
	h := newAcceptance(t)
	h.run(0, "snapshot", "--scope", "env", "base.json")
	for i, ending := range []string{"\n", "\r\n", "\r"} {
		h.write("vars.txt", []byte("\uFEFF# 合成注释"+ending+" "+ending+" HOME "+ending+"DRIFTX_SYNTH_EMPTY"+ending+"DRIFTX_SYNTH_EMPTY"+ending+"home"))
		h.run(0, "snapshot", "--env-values", "--scope", "env", "--vars-file", "vars.txt", fmt.Sprintf("out-%d.json", i))
		doc := h.document(fmt.Sprintf("out-%d.json", i))
		if len(doc.Env) != 18 || doc.Env[16].Name != "DRIFTX_SYNTH_EMPTY" || doc.Env[17].Name != "home" {
			t.Fatal("精确去重/顺序错误")
		}
	}
	invalid := [][]byte{[]byte("A=value"), []byte("A\x00B"), []byte("A B"), []byte("0A"), []byte("变量"), []byte("A #x"), []byte("A\n\uFEFFB"), []byte("\uFEFF\uFEFFA"), {0xff}, {'#', 0xed, 0xa0, 0x80}}
	for mask := 0; mask < 16; mask++ {
		name := []byte("PATH")
		for i := range name {
			if mask&(1<<i) != 0 {
				name[i] += 'a' - 'A'
			}
		}
		invalid = append(invalid, name)
	}
	for i, raw := range invalid {
		t.Run(fmt.Sprintf("非法清单%d", i), func(t *testing.T) {
			h := *h
			h.t = t
			h.write("invalid.txt", raw)
			for _, command := range []string{"snapshot", "check"} {
				r := h.run(3, "--json", command, "--scope", "path", "--dry-run", "--vars-file", "invalid.txt", "base.json")
				acceptanceJSON(t, r, "invalid_path")
			}
		})
	}
	for _, bom := range []string{"", "\uFEFF"} {
		for _, size := range []int{1 << 20, (1 << 20) + 1} {
			raw := []byte(bom + "#" + strings.Repeat("x", size-len(bom)-3) + "\nA")
			if len(raw) != size {
				t.Fatal("字节夹具错误")
			}
			h.write("limit.txt", raw)
			want := 0
			if size > 1<<20 {
				want = 3
			}
			h.run(want, "snapshot", "--scope", "env", "--vars-file", "limit.txt", fmt.Sprintf("limit-%d.json", len(bom)))
		}
	}
	for _, name := range []string{"HOME", "DRIFTX_SYNTH_EMPTY"} {
		for _, n := range []int{4096, 4097} {
			h.write("lines.txt", []byte(strings.Repeat("#忽略\n\n"+name+"\n", n)))
			want := 0
			if n > 4096 {
				want = 3
			}
			h.run(want, "snapshot", "--scope", "env", "--vars-file", "lines.txt", name+".json")
		}
	}
	for _, path := range []string{"", " ", "-", "missing", h.dir, "invalid.txt"} {
		want := 3
		code := "invalid_path"
		if path == "missing" {
			want = 4
			code = "not_found"
		}
		if path == h.dir {
			code = "not_a_file"
		}
		acceptanceJSON(t, h.run(want, "--json", "snapshot", "--vars-file="+path, "no.json"), code)
		h.run(0, "diff", "--vars-file="+path, "base.json", "base.json")
	}
	for _, args := range [][]string{{"snapshot"}, {"check"}, {"diff"}, {"snapshot", "--vars-file"}, {"check", "--scope", "PATH", "base.json"}} {
		acceptanceJSON(t, h.run(2, append([]string{"--json"}, args...)...), "usage_error")
	}
	h.write("bad.json", []byte(`{"schema":"wrong"}`))
	acceptanceJSON(t, h.run(3, "--json", "check", "--vars-file", "missing", "bad.json"), "invalid_snapshot")
	acceptanceJSON(t, h.run(4, "--json", "check", "--tools-file", "missing", "--vars-file", "invalid.txt", "base.json"), "not_found")
	h.write("valid.txt", []byte("# 合法空清单"))
	h.run(0, "snapshot", "--scope", "path", "--vars-file", "missing", "--vars-file", "valid.txt", "last.json")
}

func TestBinaryAcceptanceSchemaScopeAndDryRun(t *testing.T) {
	h := newAcceptance(t)
	h.run(0, "snapshot", "--scope", "path", "base.json")
	before, err := os.ReadFile(filepath.Join(h.dir, "base.json"))
	if err != nil {
		t.Fatal(err)
	}
	h.run(0, "snapshot", "--dry-run", "new.json")
	for _, flags := range [][]string{nil, {"--dry-run"}} {
		acceptanceJSON(t, h.run(3, append([]string{"--json", "snapshot", "base.json"}, flags...)...), "snapshot_conflict")
	}
	if got, _ := os.ReadFile(filepath.Join(h.dir, "base.json")); !bytes.Equal(got, before) {
		t.Fatal("dry-run改写文件")
	}
	h.run(0, "check", "--scope", "path", "base.json")
	// 空 env 数组是有效采集结果，不能推断成忽略该 scope。
	acceptanceJSON(t, h.run(1, "--json", "check", "--scope", "env", "base.json"), "not_identical")
	var doc map[string]any
	if err := json.Unmarshal(before, &doc); err != nil {
		t.Fatal(err)
	}
	for _, field := range []string{"path", "tools", "env"} {
		for _, value := range []any{nil, "错误类型"} {
			copyDoc := make(map[string]any)
			for k, v := range doc {
				copyDoc[k] = v
			}
			copyDoc[field] = value
			raw, err := json.Marshal(copyDoc)
			if err != nil {
				t.Fatal(err)
			}
			h.write("bad.json", raw)
			for _, args := range [][]string{{"check", "--scope", "path", "bad.json"}, {"diff", "--scope", "path", "bad.json", "base.json"}} {
				acceptanceJSON(t, h.run(3, append([]string{"--json"}, args...)...), "invalid_snapshot")
			}
		}
	}
	// 子进程没有 NO_COLOR 时，重定向仍自动无色；显式 --no-color 保持结果一致。
	h.env = slices.DeleteFunc(h.env, func(s string) bool { return strings.HasPrefix(s, "NO_COLOR=") })
	for _, flags := range [][]string{nil, {"--no-color"}} {
		r := h.run(1, append(flags, "check", "--scope", "env", "base.json")...)
		if strings.Contains(r.out+r.err, "\x1b[") {
			t.Fatal("非TTY含颜色")
		}
	}
}

func TestBinaryAcceptanceToolsAndProbe(t *testing.T) {
	h := newAcceptance(t)
	stubDir := filepath.Join(h.dir, "stubsrc")
	if err := os.Mkdir(stubDir, 0o700); err != nil {
		t.Fatal(err)
	}
	source := strings.Replace(touchStubSrc, `"os"`, `"os"; "strings"`, 1)
	source = strings.Replace(source, `[]byte("ran")`, `[]byte(strings.Join(os.Args[1:], " "))`, 1)
	if err := os.WriteFile(filepath.Join(stubDir, "main.go"), []byte(source), 0o600); err != nil {
		t.Fatal(err)
	}
	built := filepath.Join(h.dir, exeName("stub"))
	cmd := exec.Command("go", "build", "-o", built, filepath.Join(stubDir, "main.go"))
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("假工具构建：%v %s", err, out)
	}
	binDir := filepath.Join(h.dir, "bin")
	for _, name := range []string{"git", "go", "Custom"} {
		copyExe(t, built, filepath.Join(binDir, exeName(name)))
	}
	h.write("extra.txt", []byte("\uFEFF# 合成\rgit\rCustom\rCustom\r"))
	h.run(0, "snapshot", "--scope", "tools", "--tools-file", "extra.txt", "off.json")
	doc := h.document("off.json")
	if len(doc.Tools) != 11 || doc.Tools[10].Name != "Custom" {
		t.Fatal("工具冻结/去重错误")
	}
	for _, name := range []string{"git", "go", "Custom"} {
		if fileExists(filepath.Join(binDir, exeName(name)) + ".ran") {
			t.Fatal("缺省不应探测")
		}
	}
	h.run(0, "snapshot", "--scope", "tools", "--tools-file", "extra.txt", "--probe-version", "on.json")
	for _, name := range []string{"git", "go", "Custom"} {
		raw, err := os.ReadFile(filepath.Join(binDir, exeName(name)) + ".ran")
		want := "--version"
		if name == "go" {
			want = "version"
		}
		if err != nil || string(raw) != want {
			t.Fatalf("%s argv=%q err=%v", name, raw, err)
		}
	}
	history := filepath.Join(h.dir, exeName("historical"))
	copyExe(t, built, history)
	doc = h.document("on.json")
	doc.Tools[0].Path = &history
	raw, err := json.Marshal(doc)
	if err != nil {
		t.Fatal(err)
	}
	h.write("history.json", raw)
	h.run(1, "check", "--scope", "tools", "--tools-file", "extra.txt", "--probe-version", "history.json")
	if fileExists(history + ".ran") {
		t.Fatal("执行了基线路径")
	}
	h.run(1, "--json", "check", "--scope", "tools", "--tools-file", "extra.txt", "on.json")
	h.run(0, "snapshot", "--scope", "env", "--tools-file", "extra.txt", "--probe-version", "disabled.json")
	h.run(0, "diff", "--tools-file", "missing", "--probe-version", "off.json", "off.json")
}
