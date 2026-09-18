package core

import (
	"context"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func scanAll(roots ...string) Outcome {
	return Scan(context.Background(), ScanRequest{Roots: roots, Kinds: AllKinds()})
}

func TestParseRoots(t *testing.T) {
	got, err := ParseRoots(nil)
	if err != nil || len(got) != 1 || got[0] != "." {
		t.Fatalf("默认 .：%v %v", got, err)
	}
	got, err = ParseRoots([]string{"a", "b"})
	if err != nil || len(got) != 2 {
		t.Fatalf("多路径：%v %v", got, err)
	}
	_, err = ParseRoots([]string{""})
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空路径应 invalid_input：%v", err)
	}
	_, err = ParseRoots([]string{"  "})
	if err == nil || err.Code != CodeInvalidInput {
		t.Fatalf("空白路径应 invalid_input：%v", err)
	}
}

func TestScanEmptyFileAndDir(t *testing.T) {
	root := t.TempDir()
	emptyDir := filepath.Join(root, "empty")
	if err := os.Mkdir(emptyDir, 0o755); err != nil {
		t.Fatal(err)
	}
	zero := filepath.Join(root, "z.txt")
	if err := os.WriteFile(zero, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	nonzero := filepath.Join(root, "n.txt")
	if err := os.WriteFile(nonzero, []byte(" \n"), 0o644); err != nil {
		t.Fatal(err)
	}
	onlyEmpty := filepath.Join(root, "has-empty")
	if err := os.Mkdir(onlyEmpty, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(onlyEmpty, "inner.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Report.EmptyFiles != 2 || out.Report.EmptyDirs != 1 {
		t.Fatalf("counts files=%d dirs=%d items=%+v", out.Report.EmptyFiles, out.Report.EmptyDirs, out.Report.Items)
	}
	kinds := map[string]string{}
	for _, it := range out.Report.Items {
		kinds[filepath.Base(it.Path)] = it.Kind
	}
	if kinds["z.txt"] != KindFile || kinds["inner.txt"] != KindFile || kinds["empty"] != KindDir {
		t.Fatalf("items=%+v", out.Report.Items)
	}
	if _, ok := kinds["has-empty"]; ok {
		t.Fatalf("含空文件的目录不应报为空目录：%+v", out.Report.Items)
	}
	if _, ok := kinds["n.txt"]; ok {
		t.Fatalf("非零字节文件不应列出：%+v", out.Report.Items)
	}
}

func TestScanRootIsEmptyDir(t *testing.T) {
	root := t.TempDir()
	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	if out.Report.EmptyDirs != 1 || out.Report.EmptyFiles != 0 {
		t.Fatalf("顶层空目录应列出：%+v", out.Report)
	}
	if out.Report.Items[0].Path != root || out.Report.Items[0].Kind != KindDir {
		t.Fatalf("item=%+v", out.Report.Items[0])
	}
}

func TestScanRootIsZeroFile(t *testing.T) {
	dir := t.TempDir()
	f := filepath.Join(dir, "zero")
	if err := os.WriteFile(f, []byte{}, 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(f)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 {
		t.Fatalf("顶层零字节文件：exit=%d %+v", out.ExitCode, out.Report)
	}
}

func TestScanNotFound(t *testing.T) {
	out := scanAll(filepath.Join(t.TempDir(), "no-such-emptyx"))
	if out.ExitCode != ExitNotFound || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("期望 4 not_found，得到 %+v", out)
	}
	if out.Report != nil {
		t.Fatalf("顶层不存在时 result 应为 null")
	}
}

func TestScanSlashOnWindows(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 覆盖 / 分隔符")
	}
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	slash := filepath.ToSlash(root)
	if !strings.Contains(slash, "/") {
		t.Fatalf("ToSlash 未产生 /：%s", slash)
	}
	out := scanAll(slash)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 {
		t.Fatalf("正斜杠根：exit=%d %+v", out.ExitCode, out.Report)
	}
}

func TestScanUTF8Name(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "空目录")
	if err := os.Mkdir(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK || out.Report.EmptyDirs != 1 {
		t.Fatalf("UTF-8 目录名：%+v", out)
	}
	if !strings.Contains(out.Report.Items[0].Path, "空目录") {
		t.Fatalf("path=%q", out.Report.Items[0].Path)
	}
}

func TestScanDedup(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root, root)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 {
		t.Fatalf("重复根应去重：%+v", out.Report)
	}
}

func TestScanSkipSymlink(t *testing.T) {
	root := t.TempDir()
	target := filepath.Join(root, "target")
	if err := os.WriteFile(target, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "link")
	if err := os.Symlink(target, link); err != nil {
		t.Skipf("本机无法创建 symlink：%v", err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	for _, it := range out.Report.Items {
		if filepath.Base(it.Path) == "link" {
			t.Fatalf("不应把链接报为空项：%+v", out.Report.Items)
		}
	}
}

func TestScanPartialPermissionUnix(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Windows ACL 权限夹具不稳定")
	}
	if os.Getuid() == 0 {
		t.Skip("root 可穿透 000 权限")
	}
	root := t.TempDir()
	locked := filepath.Join(root, "locked")
	if err := os.Mkdir(locked, 0o000); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o755) })
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitPartial {
		t.Fatalf("期望部分失败 1，得到 %d %+v", out.ExitCode, out)
	}
	if out.Report.EmptyFiles != 1 {
		t.Fatalf("仍应列出可访问的空文件：%+v", out.Report)
	}
	if len(out.Report.Errors) == 0 {
		t.Fatalf("应记录深层错误")
	}
}

func TestScanKindFilter(t *testing.T) {
	root := t.TempDir()
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	files, err := ParseKindTokens([]string{"file"})
	if err != nil {
		t.Fatal(err)
	}
	out := Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: files})
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 || out.Report.EmptyDirs != 0 || len(out.Report.Items) != 1 {
		t.Fatalf("--kind file：%+v", out.Report)
	}
	if out.Report.Items[0].Kind != KindFile {
		t.Fatalf("item=%+v", out.Report.Items[0])
	}
	if out.Report.VisitedDirs < 1 || out.Report.VisitedFiles < 1 {
		t.Fatalf("仍应完整遍历：visited files=%d dirs=%d", out.Report.VisitedFiles, out.Report.VisitedDirs)
	}

	dirs, err := ParseKindTokens([]string{"dir"})
	if err != nil {
		t.Fatal(err)
	}
	out = Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: dirs})
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 0 || out.Report.EmptyDirs != 1 || len(out.Report.Items) != 1 {
		t.Fatalf("--kind dir：%+v", out.Report)
	}
	if out.Report.Items[0].Kind != KindDir {
		t.Fatalf("item=%+v", out.Report.Items[0])
	}
}

func itemKindByBase(r *EmptyReport) map[string]string {
	m := map[string]string{}
	for _, it := range r.Items {
		m[filepath.Base(it.Path)] = it.Kind
	}
	return m
}

func mkdirAll(t *testing.T, p string) {
	t.Helper()
	if err := os.MkdirAll(p, 0o755); err != nil {
		t.Fatal(err)
	}
}

func writeEmpty(t *testing.T, p string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, nil, 0o644); err != nil {
		t.Fatal(err)
	}
}

func depthTree(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	mkdirAll(t, filepath.Join(root, "empty"))
	writeEmpty(t, filepath.Join(root, "z.txt"))
	writeEmpty(t, filepath.Join(root, "nested", "inner.txt"))
	writeEmpty(t, filepath.Join(root, "nested", "deep", "leaf.txt"))
	mkdirAll(t, filepath.Join(root, "nested", "deep", "hole"))
	return root
}

func TestScanMaxDepth(t *testing.T) {
	root := depthTree(t)
	zero := 0
	out := Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &zero})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	got := itemKindByBase(out.Report)
	if got["z.txt"] != KindFile || got["empty"] != KindDir {
		t.Fatalf("max-depth 0 应含顶层：%+v", out.Report.Items)
	}
	if _, ok := got["inner.txt"]; ok {
		t.Fatalf("max-depth 0 不应含 depth 1：%+v", out.Report.Items)
	}
	if _, ok := got["leaf.txt"]; ok {
		t.Fatalf("max-depth 0 不应含 depth 2 文件：%+v", out.Report.Items)
	}
	if _, ok := got["hole"]; ok {
		t.Fatalf("max-depth 0 不应含 depth 2 空目录：%+v", out.Report.Items)
	}
	if out.Report.MaxDepth == nil || *out.Report.MaxDepth != 0 {
		t.Fatalf("max_depth 应回显 0：%v", out.Report.MaxDepth)
	}

	one := 1
	out = Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &one})
	got = itemKindByBase(out.Report)
	if got["z.txt"] != KindFile || got["empty"] != KindDir || got["inner.txt"] != KindFile {
		t.Fatalf("max-depth 1 缺项：%+v", out.Report.Items)
	}
	if _, ok := got["leaf.txt"]; ok {
		t.Fatalf("max-depth 1 不应含 leaf：%+v", out.Report.Items)
	}
	if _, ok := got["hole"]; ok {
		t.Fatalf("max-depth 1 不应含 hole：%+v", out.Report.Items)
	}

	out = scanAll(root)
	got = itemKindByBase(out.Report)
	if got["leaf.txt"] != KindFile || got["hole"] != KindDir || got["inner.txt"] != KindFile {
		t.Fatalf("省略 max-depth 应整树：%+v", out.Report.Items)
	}
	if out.Report.MaxDepth != nil {
		t.Fatalf("省略时应 JSON null：%v", out.Report.MaxDepth)
	}
	if out.Report.Exclude != nil {
		t.Fatalf("省略 exclude 应为 null：%v", out.Report.Exclude)
	}
}

func TestScanExclude(t *testing.T) {
	root := depthTree(t)

	out := Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), Exclude: []string{"nested"}})
	got := itemKindByBase(out.Report)
	if got["z.txt"] != KindFile || got["empty"] != KindDir {
		t.Fatalf("exclude nested 应剩顶层：%+v", out.Report.Items)
	}
	if _, ok := got["inner.txt"]; ok {
		t.Fatalf("exclude nested 不应含子树：%+v", out.Report.Items)
	}
	if len(out.Report.Exclude) != 1 || out.Report.Exclude[0] != "nested" {
		t.Fatalf("exclude 应回显：%v", out.Report.Exclude)
	}

	out = Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), Exclude: []string{"*.txt"}})
	got = itemKindByBase(out.Report)
	if _, ok := got["z.txt"]; ok {
		t.Fatalf("exclude *.txt 仍含文件：%+v", out.Report.Items)
	}
	if got["empty"] != KindDir || got["hole"] != KindDir {
		t.Fatalf("exclude *.txt 应剩空目录：%+v", out.Report.Items)
	}

	out = Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), Exclude: []string{"nested", "*.txt"}})
	got = itemKindByBase(out.Report)
	if len(got) != 1 || got["empty"] != KindDir {
		t.Fatalf("多 exclude OR：%+v", out.Report.Items)
	}

	zero := 0
	out = Scan(context.Background(), ScanRequest{
		Roots:    []string{root},
		Kinds:    AllKinds(),
		MaxDepth: &zero,
		Exclude:  []string{"z.txt"},
	})
	got = itemKindByBase(out.Report)
	if _, ok := got["z.txt"]; ok {
		t.Fatalf("exclude 应先于深度去掉 z.txt：%+v", out.Report.Items)
	}
	if got["empty"] != KindDir {
		t.Fatalf("exclude z.txt 后应剩 empty：%+v", out.Report.Items)
	}

	files, err := ParseKindTokens([]string{"file"})
	if err != nil {
		t.Fatal(err)
	}
	out = Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: files, MaxDepth: &zero})
	got = itemKindByBase(out.Report)
	if len(got) != 1 || got["z.txt"] != KindFile {
		t.Fatalf("max-depth 0 + kind file：%+v", out.Report.Items)
	}
}

