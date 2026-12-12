package cli

import (
	"bytes"
	"errors"
	"github.com/xutils/xutils-go/internal/logx/core"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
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

	for _, args := range append([][]string{{"--help"}, {"--version"}, {"--completion", "bash"}, {"--stats", "-"}, {"--stats", "--json", "-"}}, [][]string{{"-"}, {"--json", "-"}, {"-q", "-"}, {"-f", "-"}, {"-f", "--json", "-"}, {"-f", "-q", "-"}}...) {
		for _, mode := range []string{"立即失败", "部分失败", "短写无错误"} {
			t.Run(strings.Join(args, " ")+"/"+mode, func(t *testing.T) {
				w := &outputFailureWriter{partial: mode == "部分失败", short: mode == "短写无错误"}
				var stderr bytes.Buffer
				code := Run(args, w, &stderr, strings.NewReader("2026-11-03T08:00:00Z INFO first\n2026-11-03T08:00:01Z WARN second\n"), false)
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
	code := Run(args, w, &stderr, strings.NewReader("2026-11-03T08:00:00Z INFO first\n2026-11-03T08:00:01Z WARN second\n"), false)
	if code != 2 {
		t.Fatalf("用法错误必须保持2：code=%d stderr=%q", code, stderr.String())
	}
}

// 编译期确认失败注入器使用与产品相同的 io.Writer 边界。
var _ io.Writer = (*outputFailureWriter)(nil)

// 文件跟随没有 EOF，输出关闭必须主动结束，而不能等业务 timeout。
func TestOutputFailureStopsFileFollow(t *testing.T) {
	for _, jsonMode := range []bool{false, true} {
		t.Run(fmtMode(jsonMode), func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "app.log")
			if err := os.WriteFile(path, []byte("2026-11-03T08:00:00Z INFO first\n2026-11-03T08:00:01Z WARN second\n"), 0600); err != nil {
				t.Fatal(err)
			}
			now := time.Date(2026, 11, 3, 8, 0, 0, 0, time.UTC)
			sleeps := 0
			stop := make(chan struct{})
			// 仅防缺陷挂死的测试看门狗；成功路径必须在第一次 Sleep 前自行返回。
			timer := time.AfterFunc(time.Second, func() { close(stop) })
			defer timer.Stop()
			ctl := core.FollowCtl{Now: func() time.Time { return now }, Sleep: func(d time.Duration) { sleeps++; now = now.Add(d) }, Poll: time.Second, Stop: stop}
			args := []string{"-f", path}
			if jsonMode {
				args = append([]string{"--json"}, args...)
			}
			w := &outputFailureWriter{}
			var stderr bytes.Buffer
			code := RunWith(args, w, &stderr, strings.NewReader(""), false, now, ctl)
			if code != 1 || w.calls != 1 || sleeps != 0 || !strings.Contains(stderr.String(), "合成stdout写入失败") {
				t.Fatalf("文件跟随未在首错取消：code=%d calls=%d sleeps=%d stderr=%q", code, w.calls, sleeps, stderr.String())
			}
			if err := os.Remove(path); err != nil {
				t.Fatalf("跟随返回后应可清理输入：%v", err)
			}
		})
	}
}
func fmtMode(jsonMode bool) string {
	if jsonMode {
		return "JSONL"
	}
	return "人读"
}

// writer 首错后，调用方保持 stdin 管道打开，CLI仍须主动退出。
func TestOutputFailureStopsOpenStdin(t *testing.T) {
	for _, flags := range [][]string{{"--input-format", "jsonl"}, {"--input-format", "jsonl", "--json"}} {
		reader, writer := io.Pipe()
		args := append([]string{"-f", "-"}, flags...)
		w := &outputFailureWriter{}
		var stderr bytes.Buffer
		done := make(chan int, 1)
		go func() { done <- Run(args, w, &stderr, reader, false) }()
		go func() { _, _ = io.WriteString(writer, "{\"time\":\"2026-11-03T08:00:00Z\",\"msg\":\"first\"}\n") }()
		select {
		case code := <-done:
			if code != 1 || w.calls != 1 {
				t.Errorf("打开的stdin未在输出首错结束：code=%d calls=%d stderr=%q", code, w.calls, stderr.String())
			}
		case <-time.After(time.Second):
			t.Error("输出失败后仍等待读取下一行")
		}
		_ = reader.Close()
		_ = writer.Close()
	}
}

func TestDiagnosticFailureChangesOnlySuccess(t *testing.T) {

	for _, short := range []bool{false, true} {
		args := []string{"-v", "-"}
		w := &outputFailureWriter{short: short}
		var stdout bytes.Buffer
		code := Run(args, &stdout, w, strings.NewReader("2026-11-03T08:00:00Z INFO first\n"), false)
		if code != 1 || w.calls != 1 || stdout.Len() == 0 {
			t.Fatalf("成功命令诊断流失败必须退出1：code=%d calls=%d stdout=%q", code, w.calls, stdout.String())
		}
		args = []string{"--json", "--unknown-output-test"}
		w = &outputFailureWriter{short: short}
		stdout.Reset()
		code = Run(args, &stdout, w, strings.NewReader("2026-11-03T08:00:00Z INFO first\n"), false)
		if code != 2 || w.calls != 1 {
			t.Fatalf("已有用法错误码不应被诊断失败覆盖：code=%d calls=%d", code, w.calls)
		}
	}
}

func TestResultFailurePreservesBusinessError(t *testing.T) {
	for index, args := range [][]string{{"--json", "--input-format", "bad", "-"}, {"--json", filepath.Join(t.TempDir(), "missing")}} {
		want := 3
		if index > 0 {
			want = 4
		}
		for _, short := range []bool{false, true} {
			w := &outputFailureWriter{short: short}
			var stderr bytes.Buffer
			code := Run(args, w, &stderr, strings.NewReader(""), false)
			if code != want || w.calls != 1 || strings.Count(stderr.String(), "输出错误") != 1 {
				t.Fatalf("业务失败码优先：code=%d want=%d calls=%d stderr=%q", code, want, w.calls, stderr.String())
			}
		}
	}
}
