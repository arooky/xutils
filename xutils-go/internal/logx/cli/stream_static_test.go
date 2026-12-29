package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/logx/core"
	"github.com/xutils/xutils-go/internal/logx/output"
)

func TestStaticStreamHumanEmptyMessageMatchesExistingRenderer(t *testing.T) {
	for _, body := range []string{"INFO ", "INFO \nINFO ", "INFO \nINFO x", "INFO x\nINFO "} {
		for _, quiet := range []bool{true, false} {
			args := []string{"-"}
			if quiet {
				args = []string{"-q", "-"}
			}
			var stdout, stderr bytes.Buffer
			code := RunAt(args, &stdout, &stderr, strings.NewReader(body), false, time.Time{})
			report := core.Scan([]string{"-"}, strings.NewReader(body), core.Filter{}).Report
			want := output.FormatResult(report, quiet, false)
			if want != "" {
				want += "\n"
			}
			if code != 0 || stderr.Len() != 0 || stdout.String() != want {
				t.Fatalf("body=%q quiet=%v want=%q actual=%q err=%s", body, quiet, want, stdout.String(), stderr.String())
			}
		}
	}
}

func TestStaticSpillCLIHasSameJSONOrderForUnsortedAndDuplicateInputs(t *testing.T) {
	dir := t.TempDir()
	paths := []string{filepath.Join(dir, "a.log"), filepath.Join(dir, "b.log")}
	for i, path := range paths {
		var text strings.Builder
		for n := 0; n < 7000; n++ {
			stamp := "2026-01-02T00:00:02Z INFO "
			if (n+i)%3 == 0 {
				stamp = "2026-01-02T00:00:01+00:00 ERROR "
			}
			if n%7 == 0 {
				stamp = "INFO "
			}
			text.WriteString(stamp + strings.Repeat("x", 100) + "\n")
		}
		if err := os.WriteFile(path, []byte(text.String()), 0600); err != nil {
			t.Fatal(err)
		}
	}
	// 重复argv是独立文件序号与独立窗口，不去重。
	paths = append(paths, paths[0])
	before, after := 1, 1
	filter, err := core.ParseFilter("error", "", "", time.Time{})
	if err != nil {
		t.Fatal(err)
	}
	window := core.Context{Before: &before, After: &after}
	wantOutcome := core.ScanFiles(paths, paths, nil, filter, nil, window, core.Input{})
	var want bytes.Buffer
	if err := output.WriteJSON(&want, wantOutcome.Report, true, nil); err != nil {
		t.Fatal(err)
	}
	args := append([]string{"--json", "--level", "error", "-C", "1"}, paths...)
	var stdout, stderr bytes.Buffer
	if code := RunAt(args, &stdout, &stderr, nil, false, time.Time{}); code != 0 || stderr.Len() != 0 {
		t.Fatalf("code=%d err=%s", code, stderr.String())
	}
	if !bytes.Equal(want.Bytes(), stdout.Bytes()) {
		t.Fatal("乱序多文件/重复参数/上下文溢写改变JSON顺序或字段")
	}
	badTemp := filepath.Join(t.TempDir(), "missing")
	for _, name := range []string{"TMPDIR", "TMP", "TEMP"} {
		t.Setenv(name, badTemp)
	}
	stdout.Reset()
	stderr.Reset()
	if code := RunAt(args, &stdout, &stderr, nil, false, time.Time{}); code != 1 {
		t.Fatalf("临时磁盘失败必须返回1：%d", code)
	}
	var env struct {
		OK     bool `json:"ok"`
		Result any  `json:"result"`
		Error  struct {
			Code string `json:"code"`
		} `json:"error"`
	}
	if err := json.Unmarshal(stdout.Bytes(), &env); err != nil || env.OK || env.Result != nil || env.Error.Code != "io_error" {
		t.Fatalf("失败前不得泄露部分事件：%s %v", stdout.String(), err)
	}
}
