package core

import (
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestStatPath_DirSum 验证目录递归求和（apparent size）与 files/dirs 计数（文档 §8.1）。
func TestStatPath_DirSum(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{MaxDepth: 0})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("Bytes = %d, 期望 4600", rep.Bytes)
	}
	if rep.Files != 5 {
		t.Errorf("Files = %d, 期望 5", rep.Files)
	}
	if rep.Dirs != 5 { // tree, sub, deep, other, empty
		t.Errorf("Dirs = %d, 期望 5", rep.Dirs)
	}
	if rep.Type != TypeDir {
		t.Errorf("Type = %q, 期望 dir", rep.Type)
	}
	if rep.Human != "4.5 KiB" {
		t.Errorf("Human = %q, 期望 4.5 KiB", rep.Human)
	}
	if len(rep.Children) != 0 {
		t.Errorf("MaxDepth=0 时 Children 应为空，实际 %d 个", len(rep.Children))
	}
	if rep.HardlinksDeduped != 0 {
		t.Errorf("无硬链接时 HardlinksDeduped = %d, 期望 0", rep.HardlinksDeduped)
	}
	if rep.Children == nil || rep.Errors == nil {
		t.Error("Children / Errors 应非 nil（序列化为 []）")
	}
}

// TestStatPath_File 验证单个文件统计（type=file，files=1，dirs=0）。
func TestStatPath_File(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(filepath.Join(tree, "a.txt"), WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Type != TypeFile || rep.Bytes != 500 || rep.Files != 1 || rep.Dirs != 0 {
		t.Errorf("文件统计错误：type=%q bytes=%d files=%d dirs=%d", rep.Type, rep.Bytes, rep.Files, rep.Dirs)
	}
}

// TestStatPath_EmptyDir 验证空目录：bytes=0 files=0 dirs=1（含自身，文档 §8.3）。
func TestStatPath_EmptyDir(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(filepath.Join(tree, "empty"), WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 0 || rep.Files != 0 || rep.Dirs != 1 {
		t.Errorf("空目录：bytes=%d files=%d dirs=%d, 期望 0/0/1", rep.Bytes, rep.Files, rep.Dirs)
	}
	if rep.Human != "0 B" {
		t.Errorf("Human = %q, 期望 0 B", rep.Human)
	}
}

// TestStatPath_MaxDepth 验证 --max-depth 分层展开：只影响 children 报告，不影响求和（文档 §2.2）。
func TestStatPath_MaxDepth(t *testing.T) {
	tree := buildFixture(t)

	// depth=1：tree 的直接子目录 sub/other/empty（文件不进 children）
	rep1, _ := StatPath(tree, WalkOptions{MaxDepth: 1})
	if len(rep1.Children) != 3 {
		t.Fatalf("MaxDepth=1 children = %d, 期望 3", len(rep1.Children))
	}
	// 求和不受深度影响
	if rep1.Bytes != 4600 {
		t.Errorf("MaxDepth=1 Bytes = %d, 期望仍为 4600", rep1.Bytes)
	}
	for _, c := range rep1.Children {
		if len(c.Children) != 0 {
			t.Errorf("MaxDepth=1 时子节点 %s 不应再有 children", c.Path)
		}
	}

	// depth=2：sub 下再展开 deep
	rep2, _ := StatPath(tree, WalkOptions{MaxDepth: 2})
	sub := findChild(rep2.Children, "sub")
	if sub == nil {
		t.Fatalf("MaxDepth=2 未找到 sub")
	}
	if len(sub.Children) != 1 || filepath.Base(sub.Children[0].Path) != "deep" {
		t.Errorf("MaxDepth=2 时 sub 应展开 deep，实际 children=%d", len(sub.Children))
	}
}

// TestStatPath_Sort 验证 --sort 按 bytes 降序（children 层，文档 §2.2/§8.1）。
func TestStatPath_Sort(t *testing.T) {
	tree := buildFixture(t)
	rep, _ := StatPath(tree, WalkOptions{MaxDepth: 1, Sort: true})
	want := []struct {
		name  string
		bytes int64
	}{{"other", 2000}, {"sub", 1500}, {"empty", 0}}
	if len(rep.Children) != len(want) {
		t.Fatalf("children = %d, 期望 %d", len(rep.Children), len(want))
	}
	for i, w := range want {
		got := rep.Children[i]
		if filepath.Base(got.Path) != w.name || got.Bytes != w.bytes {
			t.Errorf("children[%d] = %s(%d), 期望 %s(%d)", i, filepath.Base(got.Path), got.Bytes, w.name, w.bytes)
		}
	}
}

// TestSortReports 验证多路径结果按 bytes 降序稳定排序（文档 §2.2）。
func TestSortReports(t *testing.T) {
	reports := []*SizeReport{
		newReport("a", TypeDir, 100, 0, 0, 1),
		newReport("b", TypeDir, 300, 0, 0, 1),
		newReport("c", TypeDir, 200, 0, 0, 1),
	}
	SortReports(reports)
	if reports[0].Bytes != 300 || reports[1].Bytes != 200 || reports[2].Bytes != 100 {
		t.Errorf("SortReports 未按降序：%d/%d/%d", reports[0].Bytes, reports[1].Bytes, reports[2].Bytes)
	}
	// allocated 更大但 apparent 更小的项不得排到前面。
	byApparent := []*SizeReport{
		newReport("small", TypeDir, 10, 9999, 0, 1),
		newReport("large", TypeDir, 20, 1, 0, 1),
	}
	SortReports(byApparent)
	if byApparent[0].Path != "large" || byApparent[1].Path != "small" {
		t.Errorf("排序键应是 bytes 而非 allocated：%s, %s", byApparent[0].Path, byApparent[1].Path)
	}
}

// TestStatPath_NotFound 验证顶层路径不存在 → not_found（退出码 4，文档 §3）。
func TestStatPath_NotFound(t *testing.T) {
	root := t.TempDir()
	_, e := StatPath(filepath.Join(root, "missing"), WalkOptions{})
	if e == nil {
		t.Fatal("期望返回 not_found 错误")
	}
	if e.Code != CodeNotFound || e.ExitCode() != ExitNotFound {
		t.Errorf("code=%q exit=%d, 期望 not_found/4", e.Code, e.ExitCode())
	}
}

// TestCheckTopPath 验证 fail-fast 校验：不存在 → not_found(4)；空串 → invalid_input(3)。
func TestCheckTopPath(t *testing.T) {
	tree := buildFixture(t)
	if e := CheckTopPath(tree, false); e != nil {
		t.Errorf("存在的目录应通过校验，实际 %v", e)
	}
	if e := CheckTopPath(filepath.Join(tree, "nope"), false); e == nil || e.ExitCode() != ExitNotFound {
		t.Errorf("不存在路径应返回退出码 4，实际 %v", e)
	}
	if e := CheckTopPath("", false); e == nil || e.ExitCode() != ExitInvalidInput {
		t.Errorf("空串应返回退出码 3，实际 %v", e)
	}
}

// TestStatPath_HardLinkDuplicate 验证硬链接重复计数（不建 inode 去重表，文档 §5.4）。
// os.Link 在部分平台/文件系统可能不支持，失败时 Skip。
func TestStatPath_HardLinkDuplicate(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "hl")
	mustMkdir(t, dir)
	orig := filepath.Join(dir, "orig.txt")
	writeFile(t, orig, 300)
	link := filepath.Join(dir, "link.txt")
	if err := os.Link(orig, link); err != nil {
		t.Skipf("平台/文件系统不支持硬链接，跳过：%v", err)
	}
	rep, e := StatPath(dir, WalkOptions{})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	// 硬链接不去重：orig 与 link 各计 300，共 600，files=2
	if rep.Bytes != 600 {
		t.Errorf("硬链接应重复计数：Bytes = %d, 期望 600", rep.Bytes)
	}
	if rep.Files != 2 {
		t.Errorf("Files = %d, 期望 2（不去重）", rep.Files)
	}
	if rep.HardlinksDeduped != 0 {
		t.Errorf("缺省 HardlinksDeduped = %d, 期望 0", rep.HardlinksDeduped)
	}
}

func mustHardlink(t *testing.T, oldname, newname string) {
	t.Helper()
	if err := os.Link(oldname, newname); err != nil {
		t.Skipf("平台/文件系统不支持硬链接，跳过：%v", err)
	}
}

// TestStatPath_HardLinkDedupe 验证 --dedupe-hardlinks：体积只计一次，files 仍为 2，hardlinks_deduped=1。
func TestStatPath_HardLinkDedupe(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "hl")
	mustMkdir(t, dir)
	orig := filepath.Join(dir, "orig.txt")
	writeFile(t, orig, 300)
	mustHardlink(t, orig, filepath.Join(dir, "link.txt"))

	rep, e := StatPath(dir, WalkOptions{DedupeHardlinks: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 300 {
		t.Errorf("去重后 Bytes = %d, 期望 300", rep.Bytes)
	}
	if rep.Files != 2 {
		t.Errorf("Files = %d, 期望 2（不去重文件数）", rep.Files)
	}
	if rep.HardlinksDeduped != 1 {
		t.Errorf("HardlinksDeduped = %d, 期望 1", rep.HardlinksDeduped)
	}
	if rep.AllocatedBytes < 0 {
		t.Errorf("AllocatedBytes 不应为负：%d", rep.AllocatedBytes)
	}
}

// TestStatPath_HardLinkDedupeThree 验证三个名字指向同一 inode 时 hardlinks_deduped=2。
func TestStatPath_HardLinkDedupeThree(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "hl3")
	mustMkdir(t, dir)
	orig := filepath.Join(dir, "orig.txt")
	writeFile(t, orig, 100)
	mustHardlink(t, orig, filepath.Join(dir, "b.txt"))
	mustHardlink(t, orig, filepath.Join(dir, "c.txt"))

	rep, e := StatPath(dir, WalkOptions{DedupeHardlinks: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.Bytes != 100 {
		t.Errorf("去重后 Bytes = %d, 期望 100", rep.Bytes)
	}
	if rep.Files != 3 {
		t.Errorf("Files = %d, 期望 3", rep.Files)
	}
	if rep.HardlinksDeduped != 2 {
		t.Errorf("HardlinksDeduped = %d, 期望 2", rep.HardlinksDeduped)
	}
}

// TestStatPath_HardLinkDedupeAllocated 验证去重时 allocated 也只计一次。
func TestStatPath_HardLinkDedupeAllocated(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "hla")
	mustMkdir(t, dir)
	orig := filepath.Join(dir, "orig.txt")
	writeFile(t, orig, 300)
	mustHardlink(t, orig, filepath.Join(dir, "link.txt"))

	once, e := StatPath(orig, WalkOptions{})
	if e != nil {
		t.Fatalf("单文件 StatPath：%v", e)
	}
	rep, e := StatPath(dir, WalkOptions{DedupeHardlinks: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	if rep.AllocatedBytes != once.AllocatedBytes {
		t.Errorf("去重后 allocated=%d, 期望与单文件 %d 相同", rep.AllocatedBytes, once.AllocatedBytes)
	}
}

// TestStatPath_HardLinkDedupeSharedAcrossPaths 验证一次调用内跨顶层路径共享已见表。
func TestStatPath_HardLinkDedupeSharedAcrossPaths(t *testing.T) {
	root := t.TempDir()
	a := filepath.Join(root, "a.txt")
	b := filepath.Join(root, "b.txt")
	writeFile(t, a, 250)
	mustHardlink(t, a, b)

	seen := map[string]struct{}{}
	opts := WalkOptions{DedupeHardlinks: true, SeenInodes: seen}
	ra, ea := StatPath(a, opts)
	rb, eb := StatPath(b, opts)
	if ea != nil || eb != nil {
		t.Fatalf("顶层文件 StatPath：%v / %v", ea, eb)
	}
	if ra.Bytes != 250 || ra.HardlinksDeduped != 0 {
		t.Errorf("先出现的名字应计入体积：bytes=%d deduped=%d", ra.Bytes, ra.HardlinksDeduped)
	}
	if rb.Bytes != 0 || rb.HardlinksDeduped != 1 {
		t.Errorf("后出现的同 inode 应去重：bytes=%d deduped=%d", rb.Bytes, rb.HardlinksDeduped)
	}
}

func findChild(children []*SizeReport, baseName string) *SizeReport {
	for _, c := range children {
		if filepath.Base(c.Path) == baseName {
			return c
		}
	}
	return nil
}

// TestClassifyErr_UnifiedCodes 验证统一分类器（D1/D2）：notexist→not_found、permission→permission_denied、
// 其它 I/O 错误→io_error（新码）；且顶层与深层对同一错误给同码（消除修复前的不一致）。
func TestClassifyErr_UnifiedCodes(t *testing.T) {
	if got := classifyErr(fs.ErrNotExist); got != CodeNotFound {
		t.Errorf("ErrNotExist → %q, 期望 not_found", got)
	}
	if got := classifyErr(fs.ErrPermission); got != CodePermissionDenied {
		t.Errorf("ErrPermission → %q, 期望 permission_denied", got)
	}
	// 其它错误（非 notexist/permission，如 EIO/ENOTDIR 类）→ io_error 兜底（fs.ErrClosed 作代表）。
	if got := classifyErr(fs.ErrClosed); got != CodeIOError {
		t.Errorf("其它 I/O 错误 → %q, 期望 io_error", got)
	}
	// 顶层与深层同码：deepError 对同一「其它错误」也给 io_error。
	if got := deepError("x", fs.ErrClosed).Code; got != CodeIOError {
		t.Errorf("deepError(io) code=%q, 期望 io_error（与顶层同码）", got)
	}
	// io_error 的退出码为 1（一般性失败）。
	if (&Error{Code: CodeIOError}).ExitCode() != ExitFail {
		t.Errorf("io_error 退出码 = %d, 期望 1", (&Error{Code: CodeIOError}).ExitCode())
	}
}

// TestDeepError_MessageNoDupSkip 验证 #17：deepError 的 message 只写归一中文原因，
// 不再自带「已跳过」（该表述由 cli 统一加），避免「警告：跳过…已跳过」重复。
func TestDeepError_MessageNoDupSkip(t *testing.T) {
	we := deepError("x", fs.ErrPermission)
	if we.Code != CodePermissionDenied {
		t.Errorf("code=%q, 期望 permission_denied", we.Code)
	}
	if we.Message != "权限不足" {
		t.Errorf("message=%q, 期望归一短语「权限不足」", we.Message)
	}
	if strings.Contains(we.Message, "跳过") {
		t.Errorf("deepError.message 不应含「跳过」（由 cli 表达）：%q", we.Message)
	}
}

// TestStatPath_SortStableEqualBytes 验证 --sort 对 bytes 相等的子目录保持稳定序（#12）：
// sort.SliceStable 保留文件系统返回序（Go 的 os.ReadDir 按文件名升序返回），
// 故两个等字节子目录 aaa/bbb 按返回序（名字序）出现，不因排序而交换。
func TestStatPath_SortStableEqualBytes(t *testing.T) {
	base := t.TempDir()
	root := filepath.Join(base, "root")
	// aaa 与 bbb 各含 200 字节（相等）；zzz 含 100 字节（更小）。
	writeFile(t, filepath.Join(root, "aaa", "f.txt"), 200)
	writeFile(t, filepath.Join(root, "bbb", "f.txt"), 200)
	writeFile(t, filepath.Join(root, "zzz", "f.txt"), 100)

	rep, e := StatPath(root, WalkOptions{MaxDepth: 1, Sort: true})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if len(rep.Children) != 3 {
		t.Fatalf("children=%d, 期望 3", len(rep.Children))
	}
	// 降序：zzz(100) 最小排最后；aaa(200) 与 bbb(200) 相等，稳定序保持返回序 aaa 在 bbb 前。
	want := []string{"aaa", "bbb", "zzz"}
	for i, w := range want {
		if got := filepath.Base(rep.Children[i].Path); got != w {
			t.Errorf("children[%d]=%s, 期望 %s", i, got, w)
		}
	}
}
