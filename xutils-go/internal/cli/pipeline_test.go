package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/output"
)

func TestPipelinePreflight(t *testing.T) {
	for _, tc := range []struct {
		flag, value string
		code        int
		machine     string
	}{
		{"--max-depth", "-1", 2, "usage_error"},
		{"--max-visited", "-1", 2, "usage_error"},
		{"--jobs", "0", 3, "invalid_input"},
		{"--exclude", "[", 3, "invalid_input"},
		{"--exclude", "", 3, "invalid_input"},
	} {
		t.Run(tc.flag+tc.value, func(t *testing.T) {
			for _, mode := range [][]string{nil, {"--read0", "--json"}} {
				args := append(mode, "-", tc.flag, tc.value)
				var out, diag bytes.Buffer
				code := runWith(args, &out, &diag, topNoRead{t}, false, false)
				if code != tc.code || !strings.Contains(diag.String(), tc.flag) {
					t.Fatalf("%q: code=%d stderr=%q", args, code, diag.String())
				}
				if mode == nil {
					if out.Len() != 0 {
						t.Fatalf("人类轨不应输出结果：%q", out.String())
					}
					continue
				}
				var env output.Envelope
				if err := json.Unmarshal(out.Bytes(), &env); err != nil || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != tc.machine {
					t.Fatalf("错误信封：%s", out.String())
				}
			}
		})
	}
}

func TestPipelineRecordLimit(t *testing.T) {
	const limit = 1 << 20
	exact := strings.Repeat("甲", limit/3) + "x"
	for _, tc := range []struct {
		name, prefix, suffix string
		nul                  bool
	}{
		{"LF", "", "\n", false}, {"CRLF", "", "\r\n", false}, {"BOM", utf8BOM, "\r\n", false}, {"EOF", "", "", false}, {"NUL", "", "\x00", true}, {"NUL_EOF", "", "", true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			got, err := readStdinPaths(strings.NewReader(tc.prefix+exact+tc.suffix), tc.nul)
			if err != nil || len(got) != 1 || got[0] != exact {
				t.Fatalf("恰好 1 MiB，记录数=%d err=%v", len(got), err)
			}
			args := []string{"-"}
			if tc.nul {
				args = []string{"--read0", "-"}
			}
			env, _, code := runTopJSON(t, tc.prefix+exact+"y"+tc.suffix, args...)
			if code != 1 || env.Result != nil || env.Error == nil || env.Error.Code != "io_error" || !strings.Contains(env.Error.Message, "stdin") {
				t.Fatal("超限应在读取清单时整批拒绝")
			}
		})
	}
}

type pipelineWriter struct {
	calls int
	fault error
}

func (w *pipelineWriter) Write(p []byte) (int, error) {
	w.calls++
	return len(p) - 1, w.fault
}

func TestPipelineFirstWriteFailure(t *testing.T) {
	root := t.TempDir()
	for _, tc := range []struct {
		args []string
		code int
	}{
		{[]string{"--help"}, 1}, {[]string{"-V"}, 1}, {[]string{"--completion", "bash"}, 1},
		{[]string{root, root}, 1}, {[]string{"--json", root}, 1}, {[]string{"--json", filepath.Join(root, "missing")}, 4},
	} {
		for _, fault := range []error{nil, errors.New("故障注入")} {
			w := &pipelineWriter{fault: fault}
			var diag bytes.Buffer
			code := runWith(tc.args, w, &diag, topNoRead{t}, false, false)
			if fault == nil {
				fault = io.ErrShortWrite
			}
			if code != tc.code || w.calls != 1 || strings.Count(diag.String(), "输出错误") != 1 || !strings.Contains(diag.String(), fault.Error()) {
				t.Errorf("%q 写入 %v：code=%d calls=%d stderr=%q", tc.args, fault, code, w.calls, diag.String())
			}
		}
	}
}

func TestPipelineRootLink(t *testing.T) {
	root := t.TempDir()
	link := filepath.Join(root, "链接")
	target := filepath.Join(t.TempDir(), "目标")
	writeFileAbs(t, filepath.Join(target, "data"), 17)
	if !makeDirLink(t, link, target) {
		t.Fatal("无法创建目录链接夹具")
	}
	base, _, code := runTopJSON(t, "", link)
	if code != 0 || base.Result.Paths[0].Type != "symlink" {
		t.Fatal("原始链接未识别")
	}
	ref := base.Result.Paths[0]
	for _, jobs := range []string{"1", "4"} {
		env, diag, code := runTopJSON(t, "", "--jobs", jobs, root)
		if code != 0 || diag != "" || env.Result == nil || len(env.Result.Paths) != 1 {
			t.Fatalf("扫描联接所在目录失败：%d %q", code, diag)
		}
		r := env.Result.Paths[0]
		if r.Files != 0 || r.Dirs != 1 || r.Bytes != ref.Bytes || r.AllocatedBytes != ref.AllocatedBytes {
			t.Errorf("jobs=%s 链接占用与单独统计不一致：%+v", jobs, r)
		}
	}
	for _, suffix := range []string{string(os.PathSeparator), "//"} {
		arg := link + suffix
		for _, flags := range [][]string{nil, {"--follow", "--no-follow"}, {"--follow"}} {
			env, diag, code := runTopJSON(t, "", append(flags, "--top-files", "1", arg)...)
			if code != 0 || diag != "" || env.Result == nil || len(env.Result.Paths) != 1 {
				t.Errorf("%q %q: code=%d stderr=%q", flags, arg, code, diag)
				continue
			}
			r := env.Result.Paths[0]
			if r.Path != arg {
				t.Errorf("路径拼写改变：%q", r.Path)
			}
			if len(flags) == 1 {
				if r.Type != "dir" || r.Files != 1 || r.Bytes != 17 || len(r.TopFiles.Entries) != 1 {
					t.Errorf("未跟随：%+v", r)
				}
			} else if r.Type != "symlink" || r.Files != 0 || r.Dirs != 0 || r.Bytes != ref.Bytes || r.AllocatedBytes != ref.AllocatedBytes || len(r.TopFiles.Entries) != 0 {
				t.Errorf("默认误跟随 %q：%+v", arg, r)
			}
		}
	}
}

func TestPipelineReadFailure(t *testing.T) {
	for _, args := range [][]string{{"--json", "-"}, {"--json", "--read0", "-"}} {
		var out, diag bytes.Buffer
		code := runWith(args, &out, &diag, errIfRead{}, false, false)
		var env output.Envelope
		if err := json.Unmarshal(out.Bytes(), &env); err != nil || code != 1 || env.Result != nil || env.Error == nil || env.Error.Code != "io_error" || !strings.Contains(diag.String(), "boom-read") {
			t.Fatalf("未报告读取错误：%d %q %q", code, out.String(), diag.String())
		}
	}
}
