package cli

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// 本文件覆盖 --exclude glob 排除过滤的 CLI 级测试（文档 §5.7）。

// TestRun_Exclude_SkipsMatchedDir 验证 --exclude 排除指定目录后，输出不含该目录。
func TestRun_Exclude_SkipsMatchedDir(t *testing.T) {
	buildFixtureChdir(t)
	stdout, stderr, exit := runCLI(t, "--exclude", "sub", "-d", "1", "tree")
	if exit != core.ExitOK {
		t.Fatalf("--exclude 退出码 = %d, 期望 0；stderr=%q", exit, stderr)
	}
	if strings.Contains(stdout, "tree/sub") {
		t.Errorf("--exclude sub 后不应出现 tree/sub：%q", stdout)
	}
	// 仍应包含 other 和 empty
	if !strings.Contains(stdout, "tree/other") {
		t.Errorf("应保留 tree/other：%q", stdout)
	}
	if !strings.Contains(stdout, "tree/empty") {
		t.Errorf("应保留 tree/empty：%q", stdout)
	}
}

// TestRun_Exclude_MultiplePatterns 验证多次 --exclude 同时生效。
func TestRun_Exclude_MultiplePatterns(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--exclude", "sub", "--exclude", "other", "-d", "1", "tree")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	if strings.Contains(stdout, "tree/sub") || strings.Contains(stdout, "tree/other") {
		t.Errorf("排除 sub 和 other 后不应出现：%q", stdout)
	}
	// 只剩 empty
	if !strings.Contains(stdout, "tree/empty") {
		t.Errorf("应保留 tree/empty：%q", stdout)
	}
}

// TestRun_Exclude_GlobPattern 验证 glob 模式排除（*.txt 排除所有 txt 文件）。
func TestRun_Exclude_GlobPattern(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--exclude", "*.txt", "--bytes", "tree")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	// 所有 .txt 文件被排除，bytes 应为 0
	if !strings.Contains(stdout, "0\ttree") {
		t.Errorf("排除所有 .txt 后 bytes 应为 0：%q", stdout)
	}
}

// TestRun_Exclude_JSON 验证 --exclude 在 JSON 轨下同样生效。
func TestRun_Exclude_JSON(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "--exclude", "sub", "tree")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	// JSON 中不应包含 sub 的路径
	if strings.Contains(stdout, "sub") {
		t.Errorf("JSON 轨排除 sub 后不应含 sub：%s", stdout)
	}
	// bytes 应为 3100（4600 - 1500）
	if !strings.Contains(stdout, `"bytes": 3100`) {
		t.Errorf("排除 sub 后 bytes 应为 3100：%s", stdout)
	}
}

// TestRun_Exclude_VV_Trace 验证 -vv 下排除操作有 trace 输出。
func TestRun_Exclude_VV_Trace(t *testing.T) {
	buildFixtureChdir(t)
	_, stderr, exit := runCLI(t, "-vv", "--exclude", "sub", "tree")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	if !strings.Contains(stderr, "排除") {
		t.Errorf("-vv 应输出排除 trace，实际 stderr=%q", stderr)
	}
}

// TestRun_Exclude_InvalidPattern 验证 W3：无效 glob 模式 → 退出码 3（输入无效），而非静默忽略。
func TestRun_Exclude_InvalidPattern(t *testing.T) {
	buildFixtureChdir(t)
	_, stderr, exit := runCLI(t, "--exclude", "[", "tree")
	if exit != core.ExitInvalidInput {
		t.Errorf("无效 glob 模式退出码 = %d, 期望 3", exit)
	}
	if !strings.Contains(stderr, "--exclude") {
		t.Errorf("应报错指明 --exclude 模式无效，实际 stderr=%q", stderr)
	}
}

// TestRun_Exclude_EmptyPattern 验证 W3：空 --exclude 模式 → 退出码 3（输入无效）。
func TestRun_Exclude_EmptyPattern(t *testing.T) {
	buildFixtureChdir(t)
	_, _, exit := runCLI(t, "--exclude", "", "tree")
	if exit != core.ExitInvalidInput {
		t.Errorf("空 --exclude 模式退出码 = %d, 期望 3", exit)
	}
}
