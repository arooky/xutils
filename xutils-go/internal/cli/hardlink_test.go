package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/output"
)

func mustCLIHardlink(t *testing.T, oldname, newname string) {
	t.Helper()
	if err := os.Link(oldname, newname); err != nil {
		t.Skipf("平台/文件系统不支持硬链接，跳过：%v", err)
	}
}

func setupHardlinkDir(t *testing.T) string {
	t.Helper()
	dir := t.TempDir()
	orig := filepath.Join(dir, "orig.txt")
	writeFileAbs(t, orig, 300)
	mustCLIHardlink(t, orig, filepath.Join(dir, "link.txt"))
	return dir
}

// TestRun_HardLinkDefaultStillDuplicates 验证不加 --dedupe-hardlinks 时仍各自累计（v0.3 兼容）。
func TestRun_HardLinkDefaultStillDuplicates(t *testing.T) {
	dir := setupHardlinkDir(t)
	stdout, _, exit := runCLI(t, "--bytes", dir)
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if !strings.HasPrefix(stdout, "600\t") {
		t.Errorf("缺省应重复计数 600，实际 %q", stdout)
	}
}

// TestRun_HardLinkDedupeOnce 验证 --dedupe-hardlinks --bytes 只计一次体积，stdout 仍只打印总字节。
func TestRun_HardLinkDedupeOnce(t *testing.T) {
	dir := setupHardlinkDir(t)
	stdout, stderr, exit := runCLI(t, "--dedupe-hardlinks", "--bytes", dir)
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if stderr != "" {
		t.Errorf("无 -v 时 stderr 应空，实际 %q", stderr)
	}
	if !strings.HasPrefix(stdout, "300\t") {
		t.Errorf("去重后应为 300，实际 %q", stdout)
	}
}

// TestRun_HardLinkDedupeJSON 验证 JSON 始终含 hardlinks_deduped，开启去重时为 1。
func TestRun_HardLinkDedupeJSON(t *testing.T) {
	dir := setupHardlinkDir(t)
	stdout, _, exit := runCLI(t, "--json", "--dedupe-hardlinks", dir)
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatalf("JSON：%v", err)
	}
	if env.Result == nil || len(env.Result.Paths) != 1 {
		t.Fatalf("paths 异常：%+v", env.Result)
	}
	p := env.Result.Paths[0]
	if p.Bytes != 300 {
		t.Errorf("bytes=%d, 期望 300", p.Bytes)
	}
	if p.Files != 2 {
		t.Errorf("files=%d, 期望 2", p.Files)
	}
	if p.HardlinksDeduped != 1 {
		t.Errorf("hardlinks_deduped=%d, 期望 1", p.HardlinksDeduped)
	}
}

// TestRun_HardLinkDedupeVerboseMentionsCount 验证 -v 摘要含去重次数，stdout 仍只打印总字节。
func TestRun_HardLinkDedupeVerboseMentionsCount(t *testing.T) {
	dir := setupHardlinkDir(t)
	stdout, stderr, exit := runCLI(t, "-v", "--dedupe-hardlinks", "--bytes", dir)
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if !strings.HasPrefix(stdout, "300\t") {
		t.Errorf("stdout 应仍为总字节：%q", stdout)
	}
	if !strings.Contains(stderr, "硬链接去重 1 次") {
		t.Errorf("-v 摘要应含去重次数，实际 %q", stderr)
	}
}

// TestRun_DefaultJSONHasHardlinksDedupedZero 验证不传 flag 时 JSON 仍含 hardlinks_deduped=0。
func TestRun_DefaultJSONHasHardlinksDedupedZero(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "tree")
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if !strings.Contains(stdout, `"hardlinks_deduped": 0`) {
		t.Errorf("缺省 JSON 应含 hardlinks_deduped: 0：%s", stdout)
	}
}
