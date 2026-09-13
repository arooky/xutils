//go:build !windows

package cli

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
)

// TestRun_ExitPermission_TopDenied 验证顶层目录无权限 → 退出码 5（文档 §3）。
// Windows 无等价的目录读权限语义，故本用例置于 !windows 构建标签下（文档 §8.3）。
func TestRun_ExitPermission_TopDenied(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Skip("以 root 运行会绕过目录权限，跳过")
	}
	dir := t.TempDir()
	locked := filepath.Join(dir, "locked")
	if err := os.MkdirAll(locked, 0o755); err != nil {
		t.Fatalf("MkdirAll: %v", err)
	}
	if err := os.WriteFile(filepath.Join(locked, "secret.txt"), []byte("data"), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	if err := os.Chmod(locked, 0o000); err != nil {
		t.Skipf("无法设置目录权限，跳过：%v", err)
	}

	_, _, exit := runCLI(t, locked)
	if exit != core.ExitPermission {
		t.Errorf("顶层无权限退出码 = %d, 期望 5", exit)
	}
}

// TestRun_ExitFail_PartialDeepSkip 验证深层子目录无权限 → 警告 stderr + 跳过 + 继续 + 退出码 1，
// 且 JSON 轨把跳过项收进 result.paths[].errors（文档 §3/§4.1）。
func TestRun_ExitFail_PartialDeepSkip(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Skip("以 root 运行会绕过目录权限，跳过")
	}
	dir := t.TempDir()
	open := filepath.Join(dir, "open")
	locked := filepath.Join(dir, "locked")
	if err := os.MkdirAll(open, 0o755); err != nil {
		t.Fatalf("MkdirAll: %v", err)
	}
	if err := os.MkdirAll(locked, 0o755); err != nil {
		t.Fatalf("MkdirAll: %v", err)
	}
	if err := os.WriteFile(filepath.Join(open, "a.txt"), make([]byte, 100), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	if err := os.WriteFile(filepath.Join(locked, "b.txt"), make([]byte, 200), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	if err := os.Chmod(locked, 0o000); err != nil {
		t.Skipf("无法设置目录权限，跳过：%v", err)
	}

	// 人类轨：退出码 1 + stderr 警告 + stdout 仍输出可统计部分
	stdout, stderr, exit := runCLI(t, dir)
	if exit != core.ExitFail {
		t.Errorf("部分失败退出码 = %d, 期望 1", exit)
	}
	if !strings.Contains(stderr, "警告") {
		t.Errorf("深层跳过应向 stderr 写警告，实际 %q", stderr)
	}
	if !strings.Contains(normalizeSep(stdout), "100 B") {
		t.Errorf("stdout 应含可访问部分的 100 B 汇总，实际 %q", stdout)
	}

	// JSON 轨：result 保留、ok=false、errors 收集跳过项、error=partial_failure
	jsonOut, _, jsonExit := runCLI(t, "--json", dir)
	if jsonExit != core.ExitFail {
		t.Errorf("JSON 轨部分失败退出码 = %d, 期望 1", jsonExit)
	}
	for _, want := range []string{`"ok": false`, `"partial_failure"`, `"errors":`, `"permission_denied"`} {
		if !strings.Contains(jsonOut, want) {
			t.Errorf("JSON envelope 缺少 %q\n实际：%s", want, jsonOut)
		}
	}
	if strings.Contains(jsonOut, `"result": null`) {
		t.Errorf("部分失败 result 不应为 null：%s", jsonOut)
	}
}
