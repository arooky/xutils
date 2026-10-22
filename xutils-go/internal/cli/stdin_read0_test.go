package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"os"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// errIfRead 一旦被读取就失败，用来证明用法错误路径没有碰 stdin。
type errIfRead struct{}

func (errIfRead) Read([]byte) (int, error) {
	return 0, errors.New("boom-read")
}

func TestReadStdinNUL_Split(t *testing.T) {
	cases := []struct {
		name string
		in   string
		want []string
	}{
		{name: "empty", in: "", want: nil},
		{name: "trailing_nul", in: "a\x00b\x00", want: []string{"a", "b"}},
		{name: "no_trailing_nul", in: "a\x00b", want: []string{"a", "b"}},
		{name: "empty_record", in: "a\x00\x00b\x00", want: []string{"a", "", "b"}},
		{name: "only_nul", in: "\x00", want: []string{""}},
		{name: "keep_cr_lf_space", in: "a\r\x00b\n c\x00", want: []string{"a\r", "b\n c"}},
		{name: "keep_bom", in: "\uFEFFtree\x00", want: []string{"\uFEFFtree"}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got, err := readStdinPaths(strings.NewReader(tc.in), true)
			if err != nil {
				t.Fatalf("读取失败：%v", err)
			}
			if len(got) != len(tc.want) {
				t.Fatalf("记录数 = %d, 期望 %d；got=%q", len(got), len(tc.want), got)
			}
			for i := range got {
				if got[i] != tc.want[i] {
					t.Errorf("记录[%d] = %q, 期望 %q", i, got[i], tc.want[i])
				}
			}
		})
	}
}

func TestReadStdinNUL_TooLong(t *testing.T) {
	exact := strings.Repeat("a", maxStdinRecord)
	got, err := readStdinPaths(strings.NewReader(exact), true)
	if err != nil || len(got) != 1 || len(got[0]) != maxStdinRecord {
		t.Fatalf("恰好 1 MiB 应是一条记录，err=%v len=%d", err, len(got))
	}
	_, err = readStdinPaths(strings.NewReader(exact+"b"), true)
	if err == nil {
		t.Fatal("超过 1 MiB 应失败")
	}
}

func TestRun_Read0_NoDash_DoesNotRead(t *testing.T) {
	buildFixtureChdir(t)
	cases := [][]string{
		{"--read0"},
		{"--read0", "."},
		{"--read0", "tree"},
		{"--read0", "-", "tree"},
		{"tree", "--read0"},
	}
	for _, args := range cases {
		var out, errb bytes.Buffer
		exit := runWith(args, &out, &errb, errIfRead{}, false, false)
		if exit != core.ExitUsage {
			t.Errorf("%v 退出码 = %d, 期望 2；stderr=%q stdout=%q", args, exit, errb.String(), out.String())
		}
		if out.Len() != 0 {
			t.Errorf("%v 不应写出结果，实际 %q", args, out.String())
		}
		if !strings.Contains(errb.String(), "用法") && !strings.Contains(errb.String(), "--read0") && !strings.Contains(errb.String(), "混用") {
			t.Errorf("%v stderr 应说明用法错误，实际 %q", args, errb.String())
		}
	}
	stdout, _, exit := runStdin(t, "tree\x00", "--json", "--read0", "tree")
	if exit != core.ExitUsage {
		t.Fatalf("--json --read0 tree 退出码 = %d, 期望 2", exit)
	}
	if !strings.Contains(stdout, `"usage_error"`) || !strings.Contains(stdout, `"result": null`) {
		t.Errorf("JSON 应为 usage_error + result=null：%s", stdout)
	}
}

func TestRun_Read0_RecordsAndJobs(t *testing.T) {
	buildFixtureChdir(t)

	// 末尾有 NUL 与没有 NUL 都是 tree 与 tree/empty 两条，不因尾随 NUL 多出空记录。
	for _, payload := range []string{"tree\x00tree/empty", "tree\x00tree/empty\x00"} {
		stdout, stderr, exit := runStdin(t, payload, "--json", "--read0", "-")
		if exit != 0 {
			t.Fatalf("payload %q 退出码 %d stderr %q", payload, exit, stderr)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(stdout), &env); err != nil {
			t.Fatalf("JSON：%v\n%s", err, stdout)
		}
		if env.Result == nil || len(env.Result.Paths) != 2 {
			t.Fatalf("应是两条路径：%+v", env.Result)
		}
		if env.Result.Paths[0].Path != "tree" || env.Result.Paths[1].Path != "tree/empty" {
			t.Errorf("顺序应为输入序：%q %q", env.Result.Paths[0].Path, env.Result.Paths[1].Path)
		}
	}

	// 空流 → paths=[] 退出 0。单独一个 NUL 是空记录，不是空流。
	stdout, stderr, exit := runStdin(t, "", "--json", "--read0", "-")
	if exit != 0 || !strings.Contains(stdout, `"paths": []`) {
		t.Fatalf("空流 exit=%d stderr=%q stdout=%s", exit, stderr, stdout)
	}
	stdout, _, exit = runStdin(t, "\x00", "--json", "--read0", "-")
	if exit != core.ExitInvalidInput || !strings.Contains(stdout, `"invalid_input"`) || !strings.Contains(stdout, `"result": null`) {
		t.Fatalf("单独 NUL 应是空记录退出 3：exit=%d stdout=%s", exit, stdout)
	}

	// 空记录：不跳过，不遍历其余路径（否则会统计 tree 并退出 0）。
	stdout, stderr, exit = runStdin(t, "tree\x00\x00", "--json", "--read0", "-")
	if exit != core.ExitInvalidInput {
		t.Fatalf("空记录退出码 %d, 期望 3；stderr=%q stdout=%s", exit, stderr, stdout)
	}
	if !strings.Contains(stdout, `"invalid_input"`) || !strings.Contains(stdout, `"result": null`) {
		t.Errorf("空记录应为 invalid_input 且 result=null：%s", stdout)
	}
	if strings.Contains(stdout, `"bytes"`) {
		t.Errorf("空记录不应遍历：%s", stdout)
	}

	// 不 trim：前导空格、尾随 CR 都不是 "tree"。
	for _, payload := range []string{" tree\x00", "tree\r\x00"} {
		stdout, stderr, exit = runStdin(t, payload, "--bytes", "--read0", "-")
		if exit == 0 {
			t.Fatalf("payload %q 不应被 trim 成 tree；stdout=%q stderr=%q", payload, stdout, stderr)
		}
		if stdout != "" {
			t.Errorf("失败时人类轨应无结果：%q", stdout)
		}
	}

	// 空格原样属于路径。
	if err := writeRel(t, "my file", "abcd"); err != nil {
		t.Fatal(err)
	}
	stdout, stderr, exit = runStdin(t, "my file\x00", "--bytes", "--read0", "-")
	if exit != 0 || stdout != "4\tmy file\n" {
		t.Fatalf("空格路径 exit=%d stdout=%q stderr=%q", exit, stdout, stderr)
	}

	// flag 在位置参数之后仍然生效；--jobs 4 与 --jobs 1 结果一致。
	j1, _, e1 := runStdin(t, "tree\x00", "--json", "--jobs", "1", "--read0", "-")
	j4, _, e4 := runStdin(t, "tree\x00", "-", "--read0", "--json", "--jobs", "4")
	if e1 != 0 || e4 != 0 {
		t.Fatalf("--read0 jobs 退出码 %d / %d", e1, e4)
	}
	if j1 != j4 {
		t.Errorf("--read0 --jobs 4 应与 --jobs 1 的 JSON 相等\n1=%s\n4=%s", j1, j4)
	}
}

func TestRun_Read0_TooLongAndReadError(t *testing.T) {
	payload := strings.Repeat("a", maxStdinRecord+1)
	stdout, stderr, exit := runStdin(t, payload, "--json", "--read0", "-")
	if exit != core.ExitFail || !strings.Contains(stdout, `"io_error"`) || !strings.Contains(stdout, `"result": null`) {
		t.Fatalf("过长记录 exit=%d stderr=%q stdout=%s", exit, stderr, stdout)
	}

	var out, errb bytes.Buffer
	exit = runWith([]string{"--json", "--read0", "-"}, &out, &errb, errIfRead{}, false, false)
	if exit != core.ExitFail || !strings.Contains(errb.String(), "boom-read") {
		t.Fatalf("读失败 exit=%d stderr=%q stdout=%s", exit, errb.String(), out.String())
	}
	if !strings.Contains(out.String(), `"io_error"`) || !strings.Contains(out.String(), `"result": null`) {
		t.Fatalf("读失败 JSON 应为 io_error：%s", out.String())
	}
}

func runStdinRaw(t *testing.T, stdin string, args ...string) (stdout, stderr string, exit int) {
	t.Helper()
	var outBuf, errBuf bytes.Buffer
	exit = runWith(args, &outBuf, &errBuf, strings.NewReader(stdin), false, false)
	return outBuf.String(), errBuf.String(), exit
}

func writeRel(t *testing.T, name, body string) error {
	t.Helper()
	return os.WriteFile(name, []byte(body), 0o644)
}
