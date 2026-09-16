package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// 本文件覆盖 CLI 级跨平台 --follow 行为：退出码 1（部分失败，环）与 --no-follow 优先级。
// 链接构造由平台助手 makeDirLink 提供（Windows junction / Unix symlink），无法构造时 t.Skip。

// makeLoopFixture 构造 root/sub/loop 指向祖先 root 的目录链接，形成环（继续下钻会无限递归）。
// 返回 root 的绝对路径。环使 --follow 遍历时跳过 loop 并计入 errors（symlink_loop）→ 退出码 1。
func makeLoopFixture(t *testing.T) string {
	t.Helper()
	base := t.TempDir()
	root := filepath.Join(base, "root")
	writeFileAbs(t, filepath.Join(root, "top.txt"), 50)
	sub := filepath.Join(root, "sub")
	writeFileAbs(t, filepath.Join(sub, "inner.txt"), 60)
	if !makeDirLink(t, filepath.Join(sub, "loop"), root) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}
	return root
}

// TestRun_ExitFail_SymlinkLoop 验证 #9：退出码 1（部分失败）的 CLI 级跨平台用例。
// `sizex -L <root>` 遇祖先环应 exit=1 + stderr 警告；--json 下 ok=false、error.code=partial_failure、
// errors[].code=symlink_loop。
func TestRun_ExitFail_SymlinkLoop(t *testing.T) {
	root := makeLoopFixture(t)

	// 人类轨：exit 1 + stderr 警告 + stdout 仍输出可统计部分。
	var out, errb bytes.Buffer
	if exit := run([]string{"-L", root}, &out, &errb, false, false); exit != core.ExitFail {
		t.Errorf("环导致部分失败退出码 = %d, 期望 1", exit)
	}
	if !strings.Contains(errb.String(), "警告") {
		t.Errorf("应向 stderr 写警告，实际 %q", errb.String())
	}

	// JSON 轨：ok=false + error.code=partial_failure + errors[].code=symlink_loop。
	var jout, jerrb bytes.Buffer
	if exit := run([]string{"--json", "-L", root}, &jout, &jerrb, false, false); exit != core.ExitFail {
		t.Errorf("JSON 环退出码 = %d, 期望 1", exit)
	}
	var env output.Envelope
	if err := json.Unmarshal(jout.Bytes(), &env); err != nil {
		t.Fatalf("JSON 解析失败：%v\n%s", err, jout.String())
	}
	if env.OK {
		t.Error("部分失败 ok 应为 false")
	}
	if env.Error == nil || env.Error.Code != core.CodePartialFailure {
		t.Errorf("error.code 应为 partial_failure，实际 %+v", env.Error)
	}
	if env.Result == nil {
		t.Fatal("部分失败 result 不应为 null")
	}
	found := false
	for _, p := range env.Result.Paths {
		for _, we := range p.Errors {
			if we.Code == core.CodeSymlinkLoop {
				found = true
			}
		}
	}
	if !found {
		t.Errorf("errors[] 应含 symlink_loop，实际 paths=%+v", env.Result.Paths)
	}
}

// TestRun_NoFollowPriority 验证 #11：--no-follow 优先级高于 -L（同现时不跟随），
// 并对照 -L 单独（跟随）与 --no-follow 单独（不跟随）。
func TestRun_NoFollowPriority(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	writeFileAbs(t, filepath.Join(real, "f.txt"), 300)
	root := filepath.Join(base, "root")
	if err := os.MkdirAll(root, 0o755); err != nil {
		t.Fatalf("MkdirAll root: %v", err)
	}
	// root/link 指向 root 之外的 real（含 300 字节文件），不构成环。
	if !makeDirLink(t, filepath.Join(root, "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}

	// bytesOf 以 --json 跑一次，返回顶层 bytes。
	bytesOf := func(t *testing.T, flags ...string) int64 {
		t.Helper()
		var out, errb bytes.Buffer
		args := append(append([]string{}, flags...), "--json", root)
		if exit := run(args, &out, &errb, false, false); exit != 0 {
			t.Fatalf("flags=%v 退出码 = %d, 期望 0；stderr=%q", flags, exit, errb.String())
		}
		var env output.Envelope
		if err := json.Unmarshal(out.Bytes(), &env); err != nil {
			t.Fatalf("JSON 解析失败：%v", err)
		}
		return env.Result.Paths[0].Bytes
	}

	follow := bytesOf(t, "-L")                      // 跟随 → 计入 real/f.txt 的 300 字节
	noFollowWins := bytesOf(t, "-L", "--no-follow") // -L --no-follow → 不跟随（--no-follow 胜）
	noFollow := bytesOf(t, "--no-follow")           // 单独 --no-follow → 不跟随

	if follow < 300 {
		t.Errorf("-L 单独应跟随并计入目标 300 字节，实际 bytes=%d", follow)
	}
	if noFollowWins >= 300 {
		t.Errorf("-L --no-follow 应不跟随（--no-follow 胜），实际 bytes=%d", noFollowWins)
	}
	if noFollow >= 300 {
		t.Errorf("--no-follow 单独应不跟随，实际 bytes=%d", noFollow)
	}
	if noFollowWins != noFollow {
		t.Errorf("-L --no-follow(%d) 应与 --no-follow(%d) 一致（--no-follow 胜）", noFollowWins, noFollow)
	}
}
