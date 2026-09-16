package cli

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// 本文件覆盖 -x/--one-file-system 的 CLI 级测试（文档 §5.8）。
// 在单设备测试环境下，-x 的结果应等价于不带 -x（所有目录都在同一设备上）。

// TestRun_OneFS_SameDevice 验证单设备上 -x 不影响结果（与不带 -x 输出一致）。
func TestRun_OneFS_SameDevice(t *testing.T) {
	buildFixtureChdir(t)
	// 不带 -x
	stdout1, _, exit1 := runCLI(t, "-d", "1", "tree")
	if exit1 != core.ExitOK {
		t.Fatalf("不带 -x 退出码 = %d", exit1)
	}
	// 带 -x
	stdout2, _, exit2 := runCLI(t, "-x", "-d", "1", "tree")
	if exit2 != core.ExitOK {
		t.Fatalf("-x 退出码 = %d, 期望 0", exit2)
	}
	// 单设备上结果应一致
	if stdout1 != stdout2 {
		t.Errorf("单设备上 -x 应不影响结果：\n不带 -x=%q\n带 -x=%q", stdout1, stdout2)
	}
}

// TestRun_OneFS_JSON 验证 -x 在 JSON 轨下同样正常工作。
func TestRun_OneFS_JSON(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "-x", "tree")
	if exit != core.ExitOK {
		t.Fatalf("-x JSON 退出码 = %d, 期望 0", exit)
	}
	// 单设备上应完整统计
	if !strings.Contains(stdout, `"bytes": 4600`) {
		t.Errorf("-x 单设备应完整统计 bytes=4600：%s", stdout)
	}
	if !strings.Contains(stdout, `"ok": true`) {
		t.Errorf("-x 单设备应 ok=true：%s", stdout)
	}
}

// TestRun_OneFS_ShortFlag 验证 -x 短标志等价于 --one-file-system。
func TestRun_OneFS_ShortFlag(t *testing.T) {
	buildFixtureChdir(t)
	stdout1, _, exit1 := runCLI(t, "-x", "tree")
	if exit1 != core.ExitOK {
		t.Fatalf("-x 退出码 = %d", exit1)
	}
	stdout2, _, exit2 := runCLI(t, "--one-file-system", "tree")
	if exit2 != core.ExitOK {
		t.Fatalf("--one-file-system 退出码 = %d", exit2)
	}
	if stdout1 != stdout2 {
		t.Errorf("-x 与 --one-file-system 应等价：%q vs %q", stdout1, stdout2)
	}
}

// TestRun_OneFS_VV_Trace 验证 -vv -x 在单设备上无「跨设备跳过」trace（因为都在同一设备）。
func TestRun_OneFS_VV_Trace(t *testing.T) {
	buildFixtureChdir(t)
	_, stderr, exit := runCLI(t, "-vv", "-x", "tree")
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d, 期望 0", exit)
	}
	// 单设备上不应有跨设备跳过
	if strings.Contains(stderr, "跨设备") {
		t.Errorf("单设备上不应有跨设备跳过 trace：%q", stderr)
	}
}
