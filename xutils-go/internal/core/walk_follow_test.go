package core

import (
	"os"
	"path/filepath"
	"testing"
)

// 本文件是 -L/--follow 环检测语义的回归测试（任务 #8）。
//
// 缺陷根因：修复前 accumulate 用一个在整棵顶层子树内共享、且只 push 从不 pop 的 visited
// 集合判环，导致两个兄弟链接指向同一目标（DAG 汇聚，并非环）时，第二个链接被误判为
// symlink_loop 跳过 → 假警告、退出码误为 1、目标字节少计。
// 修复：visited 改为随 DFS 递归 push/pop 的「祖先链栈」，判环只与当前栈中的祖先标识比较。
//
// 链接构造由平台助手 makeDirLink 提供：Windows 用 junction（mklink /J，无需管理员），
// Unix 用 symlink（见 link_helper_windows_test.go / link_helper_unix_test.go）。

// TestStatPath_FollowSiblingLinksDAG 回归用例 1：兄弟链接指向同一目标（DAG，非环）。
// root/a/link 与 root/b/link 均指向 root 之外的同一 real 目录（含 100B 文件）。
// --follow 应：两个链接都被跟随计数、real 内容计两次（v0.1 不去重，文档 §5.4）、
// errors 中不得出现 symlink_loop（→ cli 退出码 0）。修复前此处会误报且 bytes 少计一半。
func TestStatPath_FollowSiblingLinksDAG(t *testing.T) {
	base := t.TempDir()
	// real 置于 root 之外，root 仅含两个链接，使断言字节数恰为 real 内容的两倍。
	real := filepath.Join(base, "real")
	writeFile(t, filepath.Join(real, "f.txt"), 100)

	root := filepath.Join(base, "root")
	mustMkdir(t, filepath.Join(root, "a"))
	mustMkdir(t, filepath.Join(root, "b"))
	if !makeDirLink(t, filepath.Join(root, "a", "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}
	if !makeDirLink(t, filepath.Join(root, "b", "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}

	rep, e := StatPath(root, WalkOptions{Follow: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	// 两个链接都跟随、real 内容各计一次（不去重）：bytes=200 files=2。
	if rep.Bytes != 200 || rep.Files != 2 {
		t.Errorf("兄弟链接应各计一次：Bytes=%d Files=%d, 期望 200/2", rep.Bytes, rep.Files)
	}
	// 关键：DAG 汇聚不是环，errors 必须为空（否则 cli 会误判部分失败 → 退出码 1）。
	if len(rep.Errors) != 0 {
		t.Errorf("DAG 汇聚不应产生任何跳过 errors，实际=%+v", rep.Errors)
	}
	for _, we := range rep.Errors {
		if we.Code == CodeSymlinkLoop {
			t.Errorf("DAG 汇聚不应报 symlink_loop：%+v", we)
		}
	}
}

// TestStatPath_NoFollowSiblingLinksUnchanged 回归用例 3：默认（不带 -L）行为未变——
// 同一 DAG 结构下符号链接/junction 一律不跟随，只计链接自身字节、不进入目标、无 errors。
func TestStatPath_NoFollowSiblingLinksUnchanged(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	writeFile(t, filepath.Join(real, "f.txt"), 100)

	root := filepath.Join(base, "root")
	mustMkdir(t, filepath.Join(root, "a"))
	mustMkdir(t, filepath.Join(root, "b"))
	if !makeDirLink(t, filepath.Join(root, "a", "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}
	if !makeDirLink(t, filepath.Join(root, "b", "link"), real) {
		t.Skip("当前平台/环境无法构造目录链接，跳过")
	}

	rep, e := StatPath(root, WalkOptions{Follow: false})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	// 不跟随：目标 100B 文件不计入，files=0，无 errors（链接自身字节不计入 files）。
	// 链接自身大小取 Lstat：Windows junction 常为 0，Unix symlink 等于目标路径长度（文档 §5.3）。
	if rep.Files != 0 {
		t.Errorf("不跟随时不应计入链接目标文件：Files=%d, 期望 0", rep.Files)
	}
	var wantBytes int64
	for _, link := range []string{filepath.Join(root, "a", "link"), filepath.Join(root, "b", "link")} {
		info, lerr := os.Lstat(link)
		if lerr != nil {
			t.Fatalf("Lstat %s：%v", link, lerr)
		}
		wantBytes += info.Size()
	}
	if rep.Bytes != wantBytes {
		t.Errorf("不跟随时应只计链接自身 Lstat 大小：Bytes=%d, 期望 %d", rep.Bytes, wantBytes)
	}
	if len(rep.Errors) != 0 {
		t.Errorf("不跟随不应产生 errors，实际=%+v", rep.Errors)
	}
}

// TestStatPath_FollowAncestorCycle 回归用例 2：链接指向其自身祖先目录，构成真环。
// root/sub/loop -> root（指向祖先而非自身）。--follow 应检测到环、报 symlink_loop、
// 跳过该项、不死循环、能正常终止；非环部分照常统计（深层跳过 → cli 退出码 1）。
func TestStatPath_FollowAncestorCycle(t *testing.T) {
	base := t.TempDir()
	root := filepath.Join(base, "root")
	writeFile(t, filepath.Join(root, "top.txt"), 50)
	sub := filepath.Join(root, "sub")
	writeFile(t, filepath.Join(sub, "inner.txt"), 60)
	// sub/loop 指向祖先 root，构成环（继续下钻会无限递归）。
	if !makeDirLink(t, filepath.Join(sub, "loop"), root) {
		t.Skip("当前平台/环境无法构造指向祖先的目录链接，跳过")
	}

	rep, e := StatPath(root, WalkOptions{Follow: true})
	if e != nil {
		t.Fatalf("StatPath 返回致命错误：%v", e)
	}
	// 非环部分照常统计：top.txt(50) + sub/inner.txt(60) = 110，files=2；环目标不重复计入。
	if rep.Bytes != 110 || rep.Files != 2 {
		t.Errorf("环目标不应重复计入：Bytes=%d Files=%d, 期望 110/2", rep.Bytes, rep.Files)
	}
	// 应恰好记录一条 symlink_loop（sub/loop 指向祖先 root），且遍历已正常终止（未死循环）。
	loops := 0
	for _, we := range rep.Errors {
		if we.Code == CodeSymlinkLoop {
			loops++
		}
	}
	if loops != 1 {
		t.Errorf("应恰好记录一条 symlink_loop，实际 errors=%+v", rep.Errors)
	}
}
