package cli

import (
	"bytes"
	"errors"
	"io"
	"strings"
	"testing"
)

// outputFailureWriter 模拟立即失败和部分输出后失败。
type outputFailureWriter struct {
	partial bool
	short   bool
	calls   int
}

func (w *outputFailureWriter) Write(p []byte) (int, error) {
	w.calls++
	if w.short {
		return len(p) / 2, nil
	}
	n := 0
	if w.partial && len(p) > 1 {
		n = len(p) / 2
	}
	return n, errors.New("合成stdout写入失败")
}

func TestOutputFailure(t *testing.T) {

	for _, args := range append([][]string{{"--help"}, {"--version"}}, [][]string{{"0"}, {"-q", "127"}, {"--json", "0xC0000005"}}...) {
		for _, mode := range []string{"立即失败", "部分失败", "短写无错误"} {
			t.Run(strings.Join(args, " ")+"/"+mode, func(t *testing.T) {
				w := &outputFailureWriter{partial: mode == "部分失败", short: mode == "短写无错误"}
				var stderr bytes.Buffer
				code := Run(args, w, &stderr, false)
				if code != 1 || !strings.Contains(stderr.String(), map[bool]string{true: "short write", false: "合成stdout写入失败"}[mode == "短写无错误"]) || w.calls != 1 || strings.Count(stderr.String(), "输出错误") != 1 {
					t.Fatalf("输出失败应退出1且只写一次：code=%d calls=%d stderr=%q", code, w.calls, stderr.String())
				}
			})
		}
	}
}

func TestOutputFailurePreservesInputError(t *testing.T) {
	var stderr bytes.Buffer
	w := &outputFailureWriter{}
	args := []string{"--json", "--unknown-output-test"}
	code := Run(args, w, &stderr, false)
	if code != 2 {
		t.Fatalf("用法错误必须保持2：code=%d stderr=%q", code, stderr.String())
	}
}

// 编译期确认失败注入器使用与产品相同的 io.Writer 边界。
var _ io.Writer = (*outputFailureWriter)(nil)

func TestDiagnosticFailureChangesOnlySuccess(t *testing.T) {

	for _, short := range []bool{false, true} {
		args := []string{"-v", "127"}
		w := &outputFailureWriter{short: short}
		var stdout bytes.Buffer
		code := Run(args, &stdout, w, false)
		if code != 1 || w.calls != 1 || stdout.Len() == 0 {
			t.Fatalf("成功命令诊断流失败必须退出1：code=%d calls=%d stdout=%q", code, w.calls, stdout.String())
		}
		args = []string{"--json", "--unknown-output-test"}
		w = &outputFailureWriter{short: short}
		stdout.Reset()
		code = Run(args, &stdout, w, false)
		if code != 2 || w.calls != 1 {
			t.Fatalf("已有用法错误码不应被诊断失败覆盖：code=%d calls=%d", code, w.calls)
		}
	}
}

func TestResultFailurePreservesBusinessError(t *testing.T) {
	for index, args := range [][]string{{"--json", "not-a-number"}} {
		want := 3
		if index > 0 {
			want = 4
		}
		for _, short := range []bool{false, true} {
			w := &outputFailureWriter{short: short}
			var stderr bytes.Buffer
			code := Run(args, w, &stderr, false)
			if code != want || w.calls != 1 || strings.Count(stderr.String(), "输出错误") != 1 {
				t.Fatalf("业务失败码优先：code=%d want=%d calls=%d stderr=%q", code, want, w.calls, stderr.String())
			}
		}
	}
}

type childStreamIdentityRunner struct {
	t      *testing.T
	writer io.Writer
}

func (r childStreamIdentityRunner) LookPath(file string) (string, error) { return file, nil }
func (r childStreamIdentityRunner) Run(_ string, _ []string, _ io.Reader, stdout, stderr io.Writer) (ChildStatus, error) {
	if stdout != r.writer || stderr != r.writer {
		r.t.Error("CLI结果跟踪不得接管子进程流")
	}
	return ChildStatus{Code: 127}, nil
}
func TestResultTrackingPreservesChildStreams(t *testing.T) {
	var stdout, stderr bytes.Buffer
	code := RunWith([]string{"--json", "run", "--", "synthetic-child"}, &stdout, &stderr, false, childStreamIdentityRunner{t: t, writer: &stderr})
	if code != 0 || !strings.Contains(stdout.String(), "127") {
		t.Fatalf("子码仍在结果，不透传：code=%d stdout=%q stderr=%q", code, stdout.String(), stderr.String())
	}
}
