//go:build !windows

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

// TestStatPath_SymlinkNotFollow 验证默认不跟随符号链接（文档 §5.3）：
// 指向目录的符号链接不被进入，其目标文件不计入 files/bytes。
func TestStatPath_SymlinkNotFollow(t *testing.T) {
	base := t.TempDir()
	writeFile(t, filepath.Join(base, "outside", "file.txt"), 400)
	mustMkdir(t, filepath.Join(base, "root", "data"))
	link := filepath.Join(base, "root", "data", "link")
	if err := os.Symlink(filepath.Join(base, "outside"), link); err != nil {
		t.Skipf("无法创建符号链接，跳过：%v", err)
	}

	rep, e := StatPath(filepath.Join(base, "root"), WalkOptions{Follow: false})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Files != 0 {
		t.Errorf("不跟随时不应计入链接目标文件：Files = %d, 期望 0", rep.Files)
	}
	if rep.Bytes >= 400 {
		t.Errorf("不跟随时 bytes 不应包含目标文件 400：Bytes = %d", rep.Bytes)
	}

	// 顶层直接指向符号链接且不跟随 → type=symlink（文档 §5.3）
	linkRep, le := StatPath(link, WalkOptions{Follow: false})
	if le != nil {
		t.Fatalf("StatPath(link) 返回致命错误：%v", le)
	}
	if linkRep.Type != TypeSymlink {
		t.Errorf("顶层符号链接不跟随时 Type = %q, 期望 symlink", linkRep.Type)
	}
}

// TestStatPath_SymlinkFollow 验证 --follow 跟随符号链接进入目标统计（文档 §5.3）。
// 目标未被其它路径访问过，故不构成环。
func TestStatPath_SymlinkFollow(t *testing.T) {
	base := t.TempDir()
	writeFile(t, filepath.Join(base, "outside", "file.txt"), 400)
	mustMkdir(t, filepath.Join(base, "root", "data"))
	link := filepath.Join(base, "root", "data", "link")
	if err := os.Symlink(filepath.Join(base, "outside"), link); err != nil {
		t.Skipf("无法创建符号链接，跳过：%v", err)
	}

	rep, e := StatPath(filepath.Join(base, "root"), WalkOptions{Follow: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 400 || rep.Files != 1 {
		t.Errorf("跟随时应计入目标文件：Bytes = %d Files = %d, 期望 400/1", rep.Bytes, rep.Files)
	}
}

// TestStatPath_SymlinkCycle 验证 --follow 环检测（文档 §5.3）：
// 环被识别并跳过、计入 errors（code=symlink_loop），遍历不会死循环。
func TestStatPath_SymlinkCycle(t *testing.T) {
	base := t.TempDir()
	dir := filepath.Join(base, "dir")
	writeFile(t, filepath.Join(dir, "file.txt"), 100)
	// loop 指回 dir 自身，构成环
	if err := os.Symlink(dir, filepath.Join(dir, "loop")); err != nil {
		t.Skipf("无法创建符号链接，跳过：%v", err)
	}

	rep, e := StatPath(dir, WalkOptions{Follow: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 100 || rep.Files != 1 {
		t.Errorf("环目标不应重复计入：Bytes = %d Files = %d, 期望 100/1", rep.Bytes, rep.Files)
	}
	if len(rep.Errors) != 1 || rep.Errors[0].Code != CodeSymlinkLoop {
		t.Errorf("应记录一条 symlink_loop 跳过，实际 errors = %+v", rep.Errors)
	}
}

// TestStatPath_PermissionSkip 验证深层子目录无权限 → 跳过 + 收集 errors + 继续统计其余
// （文档 §3：最终退出码 1 的语义由 cli 判定，此处验证 core 收集 errors）。
func TestStatPath_PermissionSkip(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Skip("以 root 运行会绕过目录权限，跳过")
	}
	base := t.TempDir()
	writeFile(t, filepath.Join(base, "open", "file.txt"), 100)
	locked := filepath.Join(base, "locked")
	writeFile(t, filepath.Join(locked, "secret.txt"), 200)
	// 恢复权限以便 t.TempDir 清理
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	if err := os.Chmod(locked, 0o000); err != nil {
		t.Skipf("无法设置目录权限，跳过：%v", err)
	}

	rep, e := StatPath(base, WalkOptions{Follow: false})
	if e != nil {
		t.Fatalf("深层无权限不应是顶层致命错误：%v", e)
	}
	if rep.Bytes != 100 || rep.Files != 1 {
		t.Errorf("可访问部分应照常统计：Bytes = %d Files = %d, 期望 100/1", rep.Bytes, rep.Files)
	}
	if len(rep.Errors) != 1 || rep.Errors[0].Code != CodePermissionDenied {
		t.Errorf("应记录一条 permission_denied 跳过，实际 errors = %+v", rep.Errors)
	}
}

// TestStatPath_TopPermissionDenied 验证顶层目录本身无权限 → permission_denied（退出码 5，文档 §3）。
func TestStatPath_TopPermissionDenied(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Skip("以 root 运行会绕过目录权限，跳过")
	}
	base := t.TempDir()
	locked := filepath.Join(base, "locked")
	writeFile(t, filepath.Join(locked, "secret.txt"), 200)
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	if err := os.Chmod(locked, 0o000); err != nil {
		t.Skipf("无法设置目录权限，跳过：%v", err)
	}

	_, e := StatPath(locked, WalkOptions{})
	if e == nil {
		t.Fatal("顶层目录无权限应返回致命错误")
	}
	if e.Code != CodePermissionDenied || e.ExitCode() != ExitPermission {
		t.Errorf("code=%q exit=%d, 期望 permission_denied/5", e.Code, e.ExitCode())
	}
}

// TestClassifyErr_ELOOP 验证统一分类器对 Unix 符号链接环错误（syscall.ELOOP）归为 symlink_loop（D1）。
func TestClassifyErr_ELOOP(t *testing.T) {
	err := &os.PathError{Op: "stat", Path: "x", Err: syscall.ELOOP}
	if got := classifyErr(err); got != CodeSymlinkLoop {
		t.Errorf("ELOOP → %q, 期望 symlink_loop", got)
	}
}

// TestStatPath_TopSymlinkLoop 验证 -L 下顶层路径自身成环（item 4）：a→b、b→a 构成符号链接环，
// --follow 时 os.Stat 触发 ELOOP，classifyTopError 应显式识别为 symlink_loop（退出码 1），不再误落 not_found。
func TestStatPath_TopSymlinkLoop(t *testing.T) {
	base := t.TempDir()
	a := filepath.Join(base, "a")
	b := filepath.Join(base, "b")
	if err := os.Symlink(b, a); err != nil { // a -> b
		t.Skipf("无法创建符号链接，跳过：%v", err)
	}
	if err := os.Symlink(a, b); err != nil { // b -> a（成环）
		t.Skipf("无法创建符号链接，跳过：%v", err)
	}

	_, e := StatPath(a, WalkOptions{Follow: true})
	if e == nil {
		t.Fatal("顶层符号链接环应返回致命错误")
	}
	if e.Code != CodeSymlinkLoop {
		t.Errorf("code=%q, 期望 symlink_loop（而非 not_found）", e.Code)
	}
	if e.ExitCode() != ExitFail {
		t.Errorf("退出码=%d, 期望 1", e.ExitCode())
	}
}
