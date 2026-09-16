package cli

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// 本文件覆盖 --max-visited 护栏的 CLI 级测试（文档 §5.10）。

// TestRun_MaxVisited_ExitFail 验证 -L --max-visited 1 超限时退出码为 1（部分失败）。
func TestRun_MaxVisited_ExitFail(t *testing.T) {
	buildFixtureChdir(t)
	_, stderr, exit := runCLI(t, "-L", "--max-visited", "1", "tree")
	if exit != core.ExitFail {
		t.Errorf("-L --max-visited 1 退出码 = %d, 期望 1", exit)
	}
	if !strings.Contains(stderr, "警告") {
		t.Errorf("超限应向 stderr 写警告，实际 %q", stderr)
	}
}

// TestRun_MaxVisited_JSON 验证 JSON 轨下超限产生 partial_failure + max_visited_exceeded errors。
func TestRun_MaxVisited_JSON(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "-L", "--max-visited", "1", "tree")
	if exit != core.ExitFail {
		t.Errorf("JSON 退出码 = %d, 期望 1", exit)
	}
	if !strings.Contains(stdout, `"ok": false`) {
		t.Errorf("超限 ok 应为 false：%s", stdout)
	}
	if !strings.Contains(stdout, `"max_visited_exceeded"`) {
		t.Errorf("errors 应含 max_visited_exceeded：%s", stdout)
	}
	if !strings.Contains(stdout, `"partial_failure"`) {
		t.Errorf("error.code 应为 partial_failure：%s", stdout)
	}
}

// TestRun_MaxVisited_NegativeValue 验证 --max-visited 负值 → 退出码 2（用法错误）。
func TestRun_MaxVisited_NegativeValue(t *testing.T) {
	buildFixtureChdir(t)
	_, _, exit := runCLI(t, "-L", "--max-visited", "-1", "tree")
	if exit != core.ExitUsage {
		t.Errorf("--max-visited 负值退出码 = %d, 期望 2", exit)
	}
}

// TestRun_MaxVisited_ZeroUnlimited 验证 --max-visited 0 表示无限制（完整遍历）。
func TestRun_MaxVisited_ZeroUnlimited(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "-L", "--max-visited", "0", "--bytes", "tree")
	if exit != core.ExitOK {
		t.Fatalf("--max-visited 0 退出码 = %d, 期望 0", exit)
	}
	if !strings.Contains(stdout, "4600") {
		t.Errorf("--max-visited 0 应完整遍历 bytes=4600：%q", stdout)
	}
}

// TestRun_MaxVisited_NotAffectWithoutFollow 验证不带 -L 时 --max-visited 不生效。
func TestRun_MaxVisited_NotAffectWithoutFollow(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--max-visited", "1", "--bytes", "tree")
	if exit != core.ExitOK {
		t.Fatalf("不带 -L 时退出码 = %d, 期望 0", exit)
	}
	// 不带 -L 时 --max-visited 不影响结果
	if !strings.Contains(stdout, "4600") {
		t.Errorf("不带 -L 时应完整遍历 bytes=4600：%q", stdout)
	}
}

// TestRun_MaxVisited_LargeEnough 验证 --max-visited 足够大时正常完成。
func TestRun_MaxVisited_LargeEnough(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "-L", "--max-visited", "1000", "--bytes", "tree")
	if exit != core.ExitOK {
		t.Fatalf("--max-visited 1000 退出码 = %d, 期望 0", exit)
	}
	if !strings.Contains(stdout, "4600") {
		t.Errorf("--max-visited 足够大时应完整遍历：%q", stdout)
	}
}
