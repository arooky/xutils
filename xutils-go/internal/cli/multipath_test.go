package cli

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"github.com/xutils/xutils-go/internal/output"
)

// TestRun_MultiPath_JSON 验证 #14：`sizex --json a b` 输出 len(paths)==2，
// 且 --sort 时 paths 按 bytes 降序（tree=4600 排在 small=100 前，尽管 small 参数在前）。
func TestRun_MultiPath_JSON(t *testing.T) {
	buildFixtureChdir(t) // 构造 tree/（4600 字节）并 chdir
	// 额外构造更小的 small/（100 字节）。
	if err := os.MkdirAll("small", 0o755); err != nil {
		t.Fatalf("MkdirAll small: %v", err)
	}
	if err := os.WriteFile(filepath.Join("small", "s.txt"), bytes.Repeat([]byte("y"), 100), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}

	var out, errb bytes.Buffer
	// small 参数在前，但 --sort 应按 bytes 降序把 tree 排到 paths[0]。
	if exit := run([]string{"--json", "--sort", "small", "tree"}, &out, &errb, false, false); exit != 0 {
		t.Fatalf("多路径 JSON 退出码 = %d, 期望 0；stderr=%q", exit, errb.String())
	}

	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatalf("JSON 解析失败：%v\n%s", err, out.String())
	}
	if env.Result == nil || len(env.Result.Paths) != 2 {
		t.Fatalf("paths 应含 2 个元素，实际 %+v", env.Result)
	}
	// --sort：按 bytes 降序，paths[0] 应为较大的 tree(4600)。
	if env.Result.Paths[0].Bytes < env.Result.Paths[1].Bytes {
		t.Errorf("--sort 多路径 JSON 应按 bytes 降序：paths[0]=%d paths[1]=%d",
			env.Result.Paths[0].Bytes, env.Result.Paths[1].Bytes)
	}
	if filepath.Base(env.Result.Paths[0].Path) != "tree" {
		t.Errorf("paths[0] 应为 tree（较大），实际 %q", env.Result.Paths[0].Path)
	}
}
