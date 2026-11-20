package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/output"
)

type topNoRead struct{ t *testing.T }

func (r topNoRead) Read([]byte) (int, error) {
	r.t.Fatal("新参数预检失败前不应读取 stdin")
	return 0, nil
}

func runTopJSON(t *testing.T, input string, args ...string) (output.Envelope, string, int) {
	t.Helper()
	var out, errb bytes.Buffer
	code := runWith(append([]string{"--json"}, args...), &out, &errb, strings.NewReader(input), false, false)
	var env output.Envelope
	if e := json.Unmarshal(out.Bytes(), &env); e != nil {
		t.Fatalf("JSON 无效：%v stdout=%s stderr=%s", e, out.String(), errb.String())
	}
	return env, errb.String(), code
}

func TestTopFiles_ArgumentValidationBeforeInput(t *testing.T) {
	cases := []struct {
		args    []string
		code    int
		machine string
	}{
		{[]string{"--top-files", "0", "-"}, 3, "invalid_input"},
		{[]string{"--top-files", "-1", "-"}, 3, "invalid_input"},
		{[]string{"--top-files", "10001", "-"}, 3, "invalid_input"},
		{[]string{"--top-files", "999999999999999999999999999999999999", "-"}, 3, "invalid_input"},
		{[]string{"--top-files", "abc", "-"}, 2, "usage_error"},
		{[]string{"--top-files", "1.5", "-"}, 2, "usage_error"},
		{[]string{"--top-files", "0x10", "-"}, 2, "usage_error"},
		{[]string{"-", "--top-files"}, 2, "usage_error"},
		{[]string{"--top-by", "bytes", "-"}, 2, "usage_error"},
		{[]string{"--top-files", "1", "--top-by", "unknown", "-"}, 3, "invalid_input"},
		{[]string{"--top-files", "1", "--top-by", "Bytes", "-"}, 3, "invalid_input"},
	}
	for _, tc := range cases {
		t.Run(strings.Join(tc.args, "_"), func(t *testing.T) {
			var out, errb bytes.Buffer
			code := runWith(append([]string{"--json"}, tc.args...), &out, &errb, topNoRead{t}, false, false)
			if code != tc.code {
				t.Fatalf("退出码=%d want=%d stdout=%s stderr=%s", code, tc.code, out.String(), errb.String())
			}
			var env output.Envelope
			if e := json.Unmarshal(out.Bytes(), &env); e != nil {
				t.Fatalf("错误 JSON 无效：%v stdout=%q", e, out.String())
			}
			if env.Result != nil || env.OK || env.Error == nil || env.Error.Code != tc.machine {
				t.Fatalf("错误契约：%+v", env)
			}
		})
	}
}

func TestTopFiles_InputFormsAndBoundaries(t *testing.T) {
	root := buildTreeFixture(t)
	file := filepath.Join(root, "a.txt")
	empty := filepath.Join(root, "empty")
	for _, limit := range []string{"1", "10000"} {
		env, stderr, code := runTopJSON(t, "", "--top-files", limit, root)
		if code != 0 || stderr != "" || env.Result == nil {
			t.Fatalf("合法边界 %s：%d %s", limit, code, stderr)
		}
		top := env.Result.Paths[0].TopFiles
		want := 5
		if limit == "1" {
			want = 1
		}
		if top == nil || len(top.Entries) != want {
			t.Fatalf("边界榜单 %+v", top)
		}
	}
	for _, tc := range []struct {
		name, input string
		args        []string
		roots       int
	}{
		{"positions", "", []string{root, file, empty}, 3},
		{"lines", root + "\r\n" + file + "\n\n" + empty + "\n", []string{"-"}, 3},
		{"nul", root + "\x00" + file + "\x00" + empty + "\x00", []string{"--read0", "-"}, 3},
		{"empty_lines", "", []string{"-"}, 0},
		{"empty_nul", "", []string{"--read0", "-"}, 0},
	} {
		t.Run(tc.name, func(t *testing.T) {
			env, stderr, code := runTopJSON(t, tc.input, append([]string{"--top-files", "10"}, tc.args...)...)
			if code != 0 || stderr != "" || env.Result == nil || len(env.Result.Paths) != tc.roots {
				t.Fatalf("输入结果：code=%d stderr=%s env=%+v", code, stderr, env)
			}
			if tc.roots == 3 {
				for i, want := range []int{5, 1, 0} {
					top := env.Result.Paths[i].TopFiles
					if top == nil || top.Entries == nil || len(top.Entries) != want {
						t.Fatalf("每根独立榜单：%+v", top)
					}
				}
			}
		})
	}
	t.Chdir(root)
	env, _, code := runTopJSON(t, "", "--top-files", "1")
	if code != 0 || env.Result.Paths[0].Path != "." || env.Result.Paths[0].TopFiles.Entries[0].Bytes != 2000 {
		t.Fatal("默认路径 . 语义变化")
	}
}

func TestTopFiles_InputCollectedAndTopFailFast(t *testing.T) {
	root := buildTreeFixture(t)
	missing := filepath.Join(root, "missing")
	env, _, code := runTopJSON(t, root+"\n"+missing+"\n", "--top-files", "3", "-")
	if code != 4 || env.Result != nil || env.Error == nil || env.Error.Code != "not_found" {
		t.Fatalf("顶层必须 fail-fast：%+v %d", env, code)
	}
	env, _, code = runTopJSON(t, root+"\x00\x00", "--top-files", "3", "--read0", "-")
	if code != 3 || env.Result != nil {
		t.Fatal("收齐后的空路径必须先失败")
	}
}

func TestTopFiles_ExistingStatisticsJSONAndQuiet(t *testing.T) {
	root := buildTreeFixture(t)
	plain, _, code := runTopJSON(t, "", "--max-depth", "3", "--sort", root)
	if code != 0 {
		t.Fatal(code)
	}
	env, stderr, code := runTopJSON(t, "", "--top-files", "2", "--max-depth", "3", "--sort", "-q", "-vv", root)
	if code != 0 || stderr != "" {
		t.Fatalf("quiet stderr=%s code=%d", stderr, code)
	}
	top := env.Result.Paths[0].TopFiles
	if top == nil || len(top.Entries) != 2 || top.Entries[0].Bytes != 2000 || top.Entries[1].Bytes != 800 {
		t.Fatalf("深层榜单：%+v", top)
	}
	env.Result.Paths[0].TopFiles = nil
	if !reflect.DeepEqual(env.Result, plain.Result) {
		t.Fatal("新增榜单改变旧统计/目录明细")
	}
	var out, errb bytes.Buffer
	code = runWith([]string{"--top-files", "2", "--max-depth", "3", "--bytes", "-q", "-vv", root}, &out, &errb, strings.NewReader(""), false, false)
	if code != 0 || errb.Len() != 0 || out.String() != "4600\t"+root+"\n" {
		t.Fatalf("quiet 只保留原顶层：%q stderr=%s", out.String(), errb.String())
	}
	out.Reset()
	errb.Reset()
	code = runWith([]string{"--top-files", "2", "--max-depth", "1", "--bytes", "-v", root}, &out, &errb, strings.NewReader(""), false, false)
	if code != 0 || !strings.Contains(errb.String(), "统计完成") || strings.Contains(out.String(), "统计完成") || !strings.Contains(out.String(), "bytes") || !strings.Contains(out.String(), filepath.Join(root, "sub", "deep", "d.txt")) {
		t.Fatalf("human/verbose：%s stderr=%s", out.String(), errb.String())
	}
	// 不启用时字段必须完全省略，旧 JSON golden 同时冻结其余形状。
	var raw bytes.Buffer
	if c := run([]string{"--json", root}, &raw, &errb, false, false); c != 0 || strings.Contains(raw.String(), `"top_files"`) {
		t.Fatal("未启用时新增字段泄漏")
	}
	raw.Reset()
	if c := run([]string{"--json", "--top-files", "1", filepath.Join(root, "empty")}, &raw, &errb, false, false); c != 0 || !strings.Contains(raw.String(), `"entries": []`) {
		t.Fatalf("空榜单应显式 []：%s", raw.String())
	}
}

func TestTopFiles_SortAndAllocatedAreIndependent(t *testing.T) {
	root := buildTreeFixture(t)
	base, _, code := runTopJSON(t, "", "--top-files", "2", root)
	if code != 0 {
		t.Fatal(code)
	}
	for _, flag := range []string{"--allocated", "--disk-usage", "--sort"} {
		env, _, c := runTopJSON(t, "", "--top-files", "2", flag, root)
		if c != 0 || !reflect.DeepEqual(base.Result.Paths[0].TopFiles, env.Result.Paths[0].TopFiles) {
			t.Fatalf("%s 不应隐式改变榜单排序", flag)
		}
	}
	a := filepath.Join(t.TempDir(), "a")
	b := filepath.Join(t.TempDir(), "b")
	writeFileAbs(t, filepath.Join(a, "small"), 3)
	writeFileAbs(t, filepath.Join(b, "large"), 30)
	env, _, c := runTopJSON(t, "", "--top-files", "1", "--top-by", "allocated", "--sort", a, b)
	if c != 0 || env.Result.Paths[0].Path != b || env.Result.Paths[0].Bytes != 30 {
		t.Fatal("--sort 应继续按旧 bytes 排列顶层")
	}
}

func TestTopFiles_ColorsAndHelpExamples(t *testing.T) {
	root := buildTreeFixture(t)
	for _, tc := range []struct {
		name    string
		tty     bool
		noColor bool
		env     string
		want    bool
	}{
		{"tty", true, false, "", true}, {"pipe", false, false, "", false}, {"flag", true, true, "", false}, {"environment", true, false, "1", false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Setenv("NO_COLOR", tc.env)
			args := []string{"--top-files", "1", root}
			if tc.noColor {
				args = append(args, "--no-color")
			}
			var out, errb bytes.Buffer
			if c := runWith(args, &out, &errb, strings.NewReader(""), tc.tty, false); c != 0 {
				t.Fatal(c)
			}
			if strings.Contains(out.String(), "\x1b[") != tc.want {
				t.Fatalf("颜色优先级：%q", out.String())
			}
		})
	}
	for _, args := range [][]string{{"--top-files", "10", root}, {"--top-files", "5", "--top-by", "allocated", "--json", root}} {
		var out, errb bytes.Buffer
		if c := runWith(args, &out, &errb, strings.NewReader(""), false, false); c != 0 {
			t.Fatalf("新帮助示例：%v %d %s", args, c, errb.String())
		}
		if !strings.Contains(out.String(), "allocated") {
			t.Fatalf("双指标榜单缺失：%s", out.String())
		}
	}
	var help, errb bytes.Buffer
	if c := run([]string{"--help"}, &help, &errb, false, false); c != 0 || !strings.Contains(help.String(), "sizex --top-files 10 samples/fixtures/tree") || !strings.Contains(help.String(), "sizex --top-files 5 --top-by allocated --json samples/fixtures/tree") {
		t.Fatal("两条完整定位示例未载入帮助")
	}
}

func TestTopFiles_ExecRealBinary(t *testing.T) {
	bin := buildBinary(t)
	root := buildTreeFixture(t)
	cmd := exec.Command(bin, "--json", "--top-files", "2", "--jobs", "4", root)
	var out, errb bytes.Buffer
	cmd.Stdout = &out
	cmd.Stderr = &errb
	if err := cmd.Run(); err != nil {
		t.Fatalf("真实入口失败：%v %s", err, errb.String())
	}
	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	if env.Version != "0.8.0" || !env.OK || env.Result.Paths[0].TopFiles == nil || len(env.Result.Paths[0].TopFiles.Entries) != 2 {
		t.Fatalf("真实产物新增能力失败：%s", out.String())
	}
	// stdin 保持开启时，无效参数应立即退出；父进程不发送 EOF。
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	cmd = exec.CommandContext(ctx, bin, "--top-files", "0", "-")
	in, e := cmd.StdinPipe()
	if e != nil {
		t.Fatal(e)
	}
	defer in.Close()
	if err := cmd.Run(); err == nil {
		t.Fatal("非法 N 应失败")
	}
	if ctx.Err() != nil {
		t.Fatal("非法参数仍等待读取 stdin")
	}
}

func TestTopFiles_PartialFailureRetainsRanking(t *testing.T) {
	root := buildTreeFixture(t)
	if !makeDirLink(t, filepath.Join(root, "loop"), root) {
		t.Fatal("本包 CLI 环夹具不可用")
	}
	for _, jobs := range []string{"1", "4"} {
		env, stderr, code := runTopJSON(t, "", "--top-files", "2", "--max-depth", "2", "--jobs", jobs, "-L", root)
		if code != 1 || env.OK || env.Error == nil || env.Error.Code != "partial_failure" || !strings.Contains(stderr, "警告") || env.Result == nil {
			t.Fatalf("必须明确部分失败：%+v code=%d stderr=%s", env, code, stderr)
		}
		r := env.Result.Paths[0]
		if r.Bytes != 4600 || len(r.Errors) != 1 || r.Errors[0].Code != "symlink_loop" || r.TopFiles == nil || len(r.TopFiles.Entries) != 2 || r.TopFiles.Entries[0].Bytes != 2000 {
			t.Fatalf("部分失败丢失已统计榜单：%+v", r)
		}
		var out, errb bytes.Buffer
		code = runWith([]string{"--top-files", "2", "--jobs", jobs, "-L", "--bytes", root}, &out, &errb, strings.NewReader(""), false, false)
		if code != 1 || !strings.Contains(out.String(), "排序指标") || !strings.Contains(errb.String(), "警告") {
			t.Fatalf("人类轨部分失败：%q %q code=%d", out.String(), errb.String(), code)
		}
	}
}

func TestTopFiles_EnabledHumanGolden(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, code := runCLI(t, "--top-files", "2", "--bytes", "--max-depth", "1", "--sort", "tree")
	want := "4600\ttree\n2000\ttree/other\n1500\ttree/sub\n0\ttree/empty\n文件榜单（排序指标：bytes，最多 2 项）\nbytes\tallocated_bytes\tpath\n"
	// allocation 在不同卷的精确值有差异，单独冻结结构和每个文件的逻辑整数/路径。
	lines := strings.Split(strings.TrimSuffix(stdout, "\n"), "\n")
	if code != 0 || stderr != "" || len(lines) != 8 || !strings.HasPrefix(stdout, want) {
		t.Fatalf("启用人类轨 golden：code=%d stderr=%s stdout=%q", code, stderr, stdout)
	}
	for i, tc := range []struct{ bytes, path string }{{"2000", "tree/other/e.txt"}, {"800", "tree/sub/deep/d.txt"}} {
		fields := strings.Split(lines[6+i], "\t")
		if len(fields) != 3 || fields[0] != tc.bytes || fields[2] != tc.path {
			t.Fatalf("榜单行结构：%q", lines[6+i])
		}
	}
}
