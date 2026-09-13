package core

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件覆盖 -vv trace（#10）：验证遍历时的符号链接决策行与新增的两条跳过路径
// （e.Info() 失败、--follow 下 os.Stat 失败）都通过 Trace 回调记录，且结果轨（返回值）不受影响。
// 链接构造由平台助手 makeDirLink 提供（Windows junction / Unix symlink）。

// collectTrace 返回一个把 trace 行累积进 slice 的回调，便于断言。
func collectTrace(sink *[]string) func(string, ...any) {
	return func(format string, a ...any) {
		*sink = append(*sink, fmt.Sprintf(format, a...))
	}
}

// TestStatPath_TraceNoFollowLink 验证默认不跟随时，遍历到链接会输出「跳过符号链接（不跟随）」决策行，
// 且结果不受 trace 影响（不跟随 → 目标文件不计入 files）。
func TestStatPath_TraceNoFollowLink(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	writeFile(t, filepath.Join(real, "f.txt"), 100)
	root := filepath.Join(base, "root")
	mustMkdir(t, root)
	if !makeDirLink(t, filepath.Join(root, "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}

	var traces []string
	rep, e := StatPath(root, WalkOptions{Follow: false, Trace: collectTrace(&traces)})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if rep.Files != 0 {
		t.Errorf("不跟随时 Files=%d, 期望 0（结果轨不受 trace 影响）", rep.Files)
	}
	if joined := strings.Join(traces, "\n"); !strings.Contains(joined, "符号链接") {
		t.Errorf("-vv trace 应含链接决策行，实际 traces=%v", traces)
	}
}

// TestStatPath_TraceFollowBrokenLink 验证 --follow 下 os.Stat 失败（断链）的跳过路径也进 trace（#10）：
// 链接指向已删除的目标，--follow 时 os.Stat 失败 → 记录跳过 error + trace「跟随…失败」。
func TestStatPath_TraceFollowBrokenLink(t *testing.T) {
	base := t.TempDir()
	target := filepath.Join(base, "target")
	mustMkdir(t, target)
	root := filepath.Join(base, "root")
	mustMkdir(t, root)
	link := filepath.Join(root, "link")
	if !makeDirLink(t, link, target) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}
	// 删除目标，使链接变为断链：--follow 时 os.Stat(link) 失败。
	if err := os.RemoveAll(target); err != nil {
		t.Fatalf("RemoveAll target: %v", err)
	}

	var traces []string
	rep, e := StatPath(root, WalkOptions{Follow: true, Trace: collectTrace(&traces)})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if len(rep.Errors) != 1 {
		t.Fatalf("断链应产生一条跳过 error，实际 %v", rep.Errors)
	}
	if joined := strings.Join(traces, "\n"); !strings.Contains(joined, "跟随") {
		t.Errorf("-vv trace 应记录「跟随解析目标失败」，实际 traces=%v", traces)
	}
}
