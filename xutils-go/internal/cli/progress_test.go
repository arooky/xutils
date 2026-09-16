package cli

import (
	"bytes"
	"strings"
	"testing"
)

// 本文件覆盖进度指示器的启用判定（W4 --no-progress opt-out）与同步节流改造（C4/C5）的回归守卫。

// TestProgressEnabled 表驱动验证 progressEnabled 的各开关组合（文档 §5.10、W4）。
func TestProgressEnabled(t *testing.T) {
	tests := []struct {
		name        string
		stderrIsTTY bool
		opts        Options
		want        bool
	}{
		{"TTY 且无抑制项 → 启用", true, Options{}, true},
		{"非 TTY → 不启用", false, Options{}, false},
		{"JSON 轨 → 不启用", true, Options{JSON: true}, false},
		{"quiet → 不启用", true, Options{Quiet: true}, false},
		{"--no-progress → 不启用（W4 opt-out）", true, Options{NoProgress: true}, false},
		{"--no-progress 即便非 TTY 也不启用", false, Options{NoProgress: true}, false},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			if got := progressEnabled(tt.stderrIsTTY, tt.opts); got != tt.want {
				t.Errorf("progressEnabled(%v, %+v) = %v, 期望 %v", tt.stderrIsTTY, tt.opts, got, tt.want)
			}
		})
	}
}

// TestRun_ProgressAndTraceShareStderr 是 C4/C5 的回归守卫：进度指示器改为同步节流后，
// 即便 stderrIsTTY=true 且同时开启 -vv trace（两者都写同一 stderr），也在同一 goroutine 内串行执行，
// 无数据竞争、无 panic，且 stdout 结果轨不受影响。配合 `go test -race` 运行可确认无并发写竞争。
func TestRun_ProgressAndTraceShareStderr(t *testing.T) {
	buildFixtureChdir(t)
	var out, errb bytes.Buffer
	// stderrIsTTY=true → 进度路径启用；-vv → trace 启用；两者都写 errb（同步，无竞态）。
	if exit := run([]string{"-vv", "tree"}, &out, &errb, false, true); exit != 0 {
		t.Fatalf("退出码 = %d, 期望 0；stderr=%q", exit, errb.String())
	}
	// stdout 结果轨应正常（进度/trace 只写 stderr）。
	if !strings.Contains(out.String(), "tree") {
		t.Errorf("stdout 应含结果行，实际 %q", out.String())
	}
	// 快遍历（<100ms 节流窗口）不应渲染进度行，也不应写清除行（W4）。
	if strings.Contains(errb.String(), "扫描中") {
		t.Errorf("快遍历在 100ms 节流窗口内不应渲染进度行，实际 stderr=%q", errb.String())
	}
}
