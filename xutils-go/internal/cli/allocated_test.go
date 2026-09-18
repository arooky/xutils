package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// TestRun_Allocated_DoesNotChangeDefaultHuman 验证不传 --allocated 时人类轨仍为 apparent（v0.2 兼容）。
func TestRun_Allocated_DoesNotChangeDefaultHuman(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--bytes", "tree")
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if stdout != "4600\ttree\n" {
		t.Errorf("缺省 --bytes 应为 apparent 4600，实际 %q", stdout)
	}
}

// TestRun_Allocated_BytesPrintsAllocated 验证 --allocated --bytes 打印占用整数，且与 JSON allocated_bytes 同源。
func TestRun_Allocated_BytesPrintsAllocated(t *testing.T) {
	buildFixtureChdir(t)
	human, _, exit := runCLI(t, "--allocated", "--bytes", "tree")
	if exit != 0 {
		t.Fatalf("--allocated 退出码 = %d", exit)
	}
	f := strings.SplitN(strings.TrimRight(human, "\n"), "\t", 2)
	if len(f) != 2 {
		t.Fatalf("行格式异常：%q", human)
	}
	printed, err := strconv.ParseInt(f[0], 10, 64)
	if err != nil {
		t.Fatalf("size 非整数：%q", f[0])
	}
	if printed <= 0 {
		t.Errorf("allocated 打印值应 > 0，实际 %d", printed)
	}
	if printed == 4600 {
		// 允许相等（Windows 未压缩密集文件 GetCompressedFileSize 常等于 apparent），
		// 但仍须与 JSON allocated_bytes 同源。
	}

	jout, _, jexit := runCLI(t, "--json", "tree")
	if jexit != 0 {
		t.Fatalf("--json 退出码 = %d", jexit)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(jout), &env); err != nil {
		t.Fatalf("JSON：%v", err)
	}
	if env.Result == nil || len(env.Result.Paths) != 1 {
		t.Fatalf("result.paths 异常：%+v", env.Result)
	}
	alloc := env.Result.Paths[0].AllocatedBytes
	if alloc != printed {
		t.Errorf("人类轨 --allocated --bytes=%d 应与 JSON allocated_bytes=%d 同源", printed, alloc)
	}
	if env.Result.Paths[0].Bytes != 4600 {
		t.Errorf("JSON bytes 仍应为 apparent 4600，实际 %d", env.Result.Paths[0].Bytes)
	}
}

// TestRun_DiskUsage_Alias 验证 --disk-usage 与 --allocated 人类轨输出相同。
func TestRun_DiskUsage_Alias(t *testing.T) {
	buildFixtureChdir(t)
	a, _, ea := runCLI(t, "--allocated", "--bytes", "tree")
	d, _, ed := runCLI(t, "--disk-usage", "--bytes", "tree")
	if ea != 0 || ed != 0 {
		t.Fatalf("退出码 allocated=%d disk-usage=%d", ea, ed)
	}
	if a != d {
		t.Errorf("--disk-usage 应等同 --allocated：\nallocated=%q\ndisk-usage=%q", a, d)
	}
}

// TestRun_Allocated_JSONAlwaysHasField 验证不传 --allocated 时 JSON 仍含 allocated_bytes。
func TestRun_Allocated_JSONAlwaysHasField(t *testing.T) {
	buildFixtureChdir(t)
	stdout, _, exit := runCLI(t, "--json", "tree")
	if exit != 0 {
		t.Fatalf("退出码 = %d", exit)
	}
	if !strings.Contains(stdout, `"allocated_bytes"`) {
		t.Errorf("JSON 缺少 allocated_bytes：%s", stdout)
	}
	var env output.Envelope
	if err := json.Unmarshal([]byte(stdout), &env); err != nil {
		t.Fatalf("JSON：%v", err)
	}
	if env.Result.Paths[0].AllocatedBytes <= 0 {
		t.Errorf("含文件目录 allocated_bytes 应 > 0，实际 %d", env.Result.Paths[0].AllocatedBytes)
	}
}

// TestRun_Allocated_SingleFile 验证对普通文件 --allocated --bytes 退出码 0 且打印正整数（smoke 同构）。
func TestRun_Allocated_SingleFile(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "plain.txt")
	if err := os.WriteFile(p, []byte("hello sizex allocated"), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	stdout, _, exit := runCLI(t, "--allocated", "--bytes", p)
	if exit != core.ExitOK {
		t.Fatalf("退出码 = %d", exit)
	}
	f := strings.SplitN(strings.TrimRight(normalizeSep(stdout), "\n"), "\t", 2)
	if len(f) != 2 {
		t.Fatalf("行格式异常：%q", stdout)
	}
	n, err := strconv.ParseInt(f[0], 10, 64)
	if err != nil || n <= 0 {
		t.Errorf("普通文件 allocated 应为正整数，实际 %q", f[0])
	}
}
