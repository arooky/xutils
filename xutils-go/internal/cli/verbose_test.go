package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件覆盖 -q 抑制 verbose 诊断（D4/#5）与 -v 摘要耗时字段（D5）。

// TestRun_Quiet_SuppressesVerboseSummary 验证 #5/D4：-q -v 时 stderr 无「统计完成」诊断摘要，
// 但 stdout 结果轨照常（-q 只抑制 stderr 诊断，优先级高于 -v）。
func TestRun_Quiet_SuppressesVerboseSummary(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "-q", "-v", "tree")
	if exit != 0 {
		t.Fatalf("-q -v 退出码 = %d, 期望 0", exit)
	}
	if strings.Contains(stderr, "统计完成") {
		t.Errorf("-q 应抑制 -v 的 stderr 诊断摘要，实际 stderr = %q", stderr)
	}
	if stderr != "" {
		t.Errorf("-q -v 时 stderr 应为空，实际 %q", stderr)
	}
	// 结果轨（stdout）照常：-q 只输出顶层行。
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("-q 时 stdout 结果应照常，实际 %q", stdout)
	}
}

// TestRun_Quiet_SuppressesVVTrace 验证 D4：-q 也抑制 -vv 的 trace（stderr 为空）。
func TestRun_Quiet_SuppressesVVTrace(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "-q", "-vv", "tree")
	if exit != 0 {
		t.Fatalf("-q -vv 退出码 = %d, 期望 0", exit)
	}
	if stderr != "" {
		t.Errorf("-q 应抑制 -vv 的 stderr trace，实际 %q", stderr)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("-q -vv 时 stdout 结果应照常，实际 %q", stdout)
	}
}

// TestRun_Verbose_SummaryIncludesElapsed 验证 D5：-v 的 stderr 摘要含「耗时」字段，
// 且 stdout 结果轨不受影响。
func TestRun_Verbose_SummaryIncludesElapsed(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "-v", "tree")
	if exit != 0 {
		t.Fatalf("-v 退出码 = %d, 期望 0", exit)
	}
	if !strings.Contains(stderr, "统计完成") {
		t.Errorf("-v 应输出统计摘要，实际 stderr = %q", stderr)
	}
	if !strings.Contains(stderr, "耗时") {
		t.Errorf("-v 摘要应含「耗时」字段（D5），实际 stderr = %q", stderr)
	}
	if stdout != "4.5 KiB\ttree\n" {
		t.Errorf("-v 时 stdout 结果应不变，实际 %q", stdout)
	}
}

// TestRun_VV_WritesLinkTraceStderr 验证 #10（CLI 级）：-vv 下遇到符号链接/junction 时，
// 链接决策行进 stderr，而 stdout 结果轨不受影响（与不带 -vv 时逐字一致）。
func TestRun_VV_WritesLinkTraceStderr(t *testing.T) {
	dir := t.TempDir()
	real := filepath.Join(dir, "real")
	writeFileAbs(t, filepath.Join(real, "f.txt"), 100)
	root := filepath.Join(dir, "root")
	if err := os.MkdirAll(root, 0o755); err != nil {
		t.Fatalf("MkdirAll root: %v", err)
	}
	if !makeDirLink(t, filepath.Join(root, "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}

	var outVV, errVV bytes.Buffer
	if exit := run([]string{"-vv", root}, &outVV, &errVV, false, false); exit != 0 {
		t.Fatalf("-vv 退出码 = %d, 期望 0", exit)
	}
	if !strings.Contains(errVV.String(), "符号链接") {
		t.Errorf("-vv 应在 stderr 输出链接决策行，实际 %q", errVV.String())
	}

	// stdout 结果轨不受 -vv 影响：与不带 -vv 时逐字一致。
	var outPlain, errPlain bytes.Buffer
	if exit := run([]string{root}, &outPlain, &errPlain, false, false); exit != 0 {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	if outVV.String() != outPlain.String() {
		t.Errorf("-vv 不应改变 stdout 结果轨：\n带 -vv=%q\n不带=%q", outVV.String(), outPlain.String())
	}
	if errPlain.String() != "" {
		t.Errorf("不带 -vv 时 stderr 应为空，实际 %q", errPlain.String())
	}
}
