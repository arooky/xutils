package core

import (
	"bytes"
	"context"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"
)

// 本文件锁定 v0.4 只读扫描契约，不引入新 flag。文件系统用 t.TempDir 实建。

func assertCounts(t *testing.T, r *EmptyReport) {
	t.Helper()
	if r == nil {
		t.Fatal("report 为空")
	}
	files, dirs := 0, 0
	var prev string
	for i, it := range r.Items {
		if it.Path == "" || (it.Kind != KindFile && it.Kind != KindDir) {
			t.Fatalf("非法项 %+v", it)
		}
		if i > 0 && prev > it.Path {
			t.Fatalf("未按展示路径升序：%q 后于 %q", prev, it.Path)
		}
		prev = it.Path
		switch it.Kind {
		case KindFile:
			files++
		case KindDir:
			dirs++
		}
	}
	if r.EmptyFiles != files || r.EmptyDirs != dirs || files+dirs != len(r.Items) {
		t.Fatalf("计数与 items 不一致 files=%d dirs=%d items=%+v", r.EmptyFiles, r.EmptyDirs, r.Items)
	}
}

func assertNoBase(t *testing.T, r *EmptyReport, base string) {
	t.Helper()
	for _, it := range r.Items {
		if filepath.Base(it.Path) == base {
			t.Fatalf("不应包含 %s：%+v", base, r.Items)
		}
	}
}

func TestScanWhitespaceIsNotEmpty(t *testing.T) {
	root := t.TempDir()
	bodies := [][]byte{
		{' '},
		{'\n'},
		{'\r', '\n'},
		{'\t'},
		{' ', '\t', '\n'},
	}
	for i, body := range bodies {
		dir := filepath.Join(root, "d"+string(rune('a'+i)))
		if err := os.Mkdir(dir, 0o755); err != nil {
			t.Fatal(err)
		}
		name := "blank.txt"
		path := filepath.Join(dir, name)
		if err := os.WriteFile(path, body, 0o644); err != nil {
			t.Fatal(err)
		}
		out := scanAll(dir)
		if out.ExitCode != ExitOK {
			t.Fatalf("仅空白应退出 0：exit=%d err=%v body=%q", out.ExitCode, out.Err, body)
		}
		assertCounts(t, out.Report)
		if len(out.Report.Items) != 0 {
			t.Fatalf("含空白的文件不是空文件，其目录也不是空目录 body=%q items=%+v", body, out.Report.Items)
		}
	}

	zero := filepath.Join(root, "zero.txt")
	if err := os.WriteFile(zero, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(zero)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 || out.Report.Items[0].Kind != KindFile {
		t.Fatalf("零字节普通文件应列出：%+v", out)
	}
	assertCounts(t, out.Report)
}

func TestScanDotfileKeepsDirectoryNonEmpty(t *testing.T) {
	root := t.TempDir()
	hidden := filepath.Join(root, ".keep")
	if err := os.WriteFile(hidden, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	assertCounts(t, out.Report)
	if out.Report.EmptyFiles != 1 || out.Report.EmptyDirs != 0 {
		t.Fatalf("点文件占目录项：%+v", out.Report.Items)
	}
	if filepath.Base(out.Report.Items[0].Path) != ".keep" {
		t.Fatalf("path=%q", out.Report.Items[0].Path)
	}
}

func TestScanReadOnlyLeavesTreeUntouched(t *testing.T) {
	root := t.TempDir()
	body := []byte(" \n")
	file := filepath.Join(root, "blank.txt")
	if err := os.WriteFile(file, body, 0o644); err != nil {
		t.Fatal(err)
	}
	empty := filepath.Join(root, "empty")
	if err := os.Mkdir(empty, 0o755); err != nil {
		t.Fatal(err)
	}
	before, err := os.ReadFile(file)
	if err != nil {
		t.Fatal(err)
	}
	namesBefore, err := os.ReadDir(root)
	if err != nil {
		t.Fatal(err)
	}

	out := scanAll(root)
	if out.ExitCode != ExitOK || out.Report.EmptyDirs != 1 || out.Report.EmptyFiles != 0 {
		t.Fatalf("只读扫描结果：%+v", out)
	}
	after, err := os.ReadFile(file)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(before, after) {
		t.Fatalf("扫描改写了文件内容：%q → %q", before, after)
	}
	namesAfter, err := os.ReadDir(root)
	if err != nil {
		t.Fatal(err)
	}
	if len(namesBefore) != len(namesAfter) {
		t.Fatalf("扫描改变了目录项：before=%d after=%d", len(namesBefore), len(namesAfter))
	}
}

func TestScanNoEmptyAndSomeEmptyBothExitZero(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "n.txt"), []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 0 {
		t.Fatalf("没有空项也应退出 0：%+v", out)
	}
	assertCounts(t, out.Report)

	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out = scanAll(root)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 {
		t.Fatalf("发现空项也应退出 0：%+v", out)
	}
	assertCounts(t, out.Report)
}

func TestScanDashNameIsLiteral(t *testing.T) {
	root := t.TempDir()
	dashDir := filepath.Join(root, "-")
	if err := os.Mkdir(dashDir, 0o755); err != nil {
		t.Fatal(err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK || out.Report.EmptyDirs != 1 || filepath.Base(out.Report.Items[0].Path) != "-" {
		t.Fatalf("名为 - 的空目录应列出：%+v", out.Report)
	}

	fileRoot := t.TempDir()
	dashFile := filepath.Join(fileRoot, "-")
	if err := os.WriteFile(dashFile, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	out = scanAll(fileRoot)
	if out.ExitCode != ExitOK || out.Report.EmptyFiles != 1 || out.Report.Items[0].Kind != KindFile {
		t.Fatalf("名为 - 的零字节文件应列出：%+v", out.Report)
	}
	if filepath.Base(out.Report.Items[0].Path) != "-" {
		t.Fatalf("path=%q", out.Report.Items[0].Path)
	}
}

func TestScanMultiRootDedupSortAndMissing(t *testing.T) {
	parent := t.TempDir()
	a := filepath.Join(parent, "a")
	b := filepath.Join(parent, "b")
	if err := os.Mkdir(a, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(b, 0o755); err != nil {
		t.Fatal(err)
	}
	// 先扫词法更大的根，结果仍应按展示路径升序。
	out := scanAll(b, a)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 2 {
		t.Fatalf("两个空目录根：%+v", out)
	}
	assertCounts(t, out.Report)
	if out.Report.Items[0].Path != a || out.Report.Items[1].Path != b {
		t.Fatalf("排序：%+v", out.Report.Items)
	}

	alt := filepath.Join(a, "..", filepath.Base(a))
	out = scanAll(a, alt)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 1 || out.Report.Items[0].Kind != KindDir {
		t.Fatalf("同一目录的不同写法应去重：%+v", out.Report)
	}

	missing := filepath.Join(parent, "missing-emptyx")
	out = scanAll(a, missing)
	if out.ExitCode != ExitNotFound || out.Report != nil || out.Err == nil || out.Err.Code != CodeNotFound {
		t.Fatalf("任一顶层不存在应退出 4 且不给出部分结果：%+v", out)
	}
	out = scanAll(missing, b)
	if out.ExitCode != ExitNotFound || out.Report != nil {
		t.Fatalf("缺路径在前也应退出 4：%+v", out)
	}
}

func TestScanWindowsCaseAndSlashDedup(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("大小写与正斜杠去重是 Windows 路径比较")
	}
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	folded := strings.ToUpper(root)
	if folded == root {
		folded = strings.ToLower(root)
	}
	if folded == root {
		t.Skip("路径没有可折叠的大小写差异")
	}
	out := scanAll(root, folded)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 1 || out.Report.EmptyFiles != 1 {
		t.Fatalf("Windows 去重应忽略大小写：exit=%d items=%+v", out.ExitCode, out.Report)
	}
	slash := filepath.ToSlash(root)
	if !strings.Contains(slash, "/") {
		t.Fatalf("ToSlash 未产生 /：%s", slash)
	}
	out = scanAll(root, slash)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 1 {
		t.Fatalf("正斜杠与反斜杠应去重：%+v", out.Report.Items)
	}
}

func TestScanTopLevelPermission(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Windows ACL 无法稳定造出顶层 Lstat 权限失败，跳过")
	}
	if os.Getuid() == 0 {
		t.Skip("root 可穿透 000 权限")
	}
	base := t.TempDir()
	parent := filepath.Join(base, "parent")
	child := filepath.Join(parent, "secret")
	if err := os.MkdirAll(child, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(child, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(parent, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(parent, 0o755) })

	if _, err := os.Lstat(child); err == nil {
		t.Skip("本机对 000 父目录的 Lstat 仍成功，无法稳定模拟顶层权限不足")
	} else if !os.IsPermission(err) {
		t.Skipf("Lstat 失败但不是权限错误：%v", err)
	}

	out := scanAll(child)
	if out.ExitCode != ExitPermission || out.Report != nil || out.Err == nil || out.Err.Code != CodePermissionDenied {
		t.Fatalf("顶层无权限应退出 5 且不遍历：%+v", out)
	}
}

func TestScanKindDoesNotChangeVisitedOrCounts(t *testing.T) {
	root := t.TempDir()
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "blank.txt"), []byte("\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "sub", "inner.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	zero := 0
	all := Scan(context.Background(), ScanRequest{
		Roots:    []string{root},
		Kinds:    AllKinds(),
		MaxDepth: &zero,
		Exclude:  []string{"skip-none"},
	})
	files, err := ParseKindTokens([]string{"file"})
	if err != nil {
		t.Fatal(err)
	}
	onlyFile := Scan(context.Background(), ScanRequest{
		Roots:    []string{root},
		Kinds:    files,
		MaxDepth: &zero,
		Exclude:  []string{"skip-none"},
	})
	if all.ExitCode != ExitOK || onlyFile.ExitCode != ExitOK {
		t.Fatalf("all=%+v file=%+v", all, onlyFile)
	}
	assertCounts(t, all.Report)
	assertCounts(t, onlyFile.Report)
	if all.Report.VisitedFiles != onlyFile.Report.VisitedFiles || all.Report.VisitedDirs != onlyFile.Report.VisitedDirs {
		t.Fatalf("--kind 不应改变访问计数 all=%d/%d file=%d/%d",
			all.Report.VisitedFiles, all.Report.VisitedDirs, onlyFile.Report.VisitedFiles, onlyFile.Report.VisitedDirs)
	}
	// 深度 0：访问根、empty、sub，以及 z.txt / blank.txt；不访问 sub/inner.txt。
	if onlyFile.Report.VisitedFiles != 2 || onlyFile.Report.VisitedDirs != 3 {
		t.Fatalf("深度 0 访问计数 files=%d dirs=%d", onlyFile.Report.VisitedFiles, onlyFile.Report.VisitedDirs)
	}
	if onlyFile.Report.EmptyFiles != 1 || onlyFile.Report.EmptyDirs != 0 || len(onlyFile.Report.Items) != 1 {
		t.Fatalf("--kind file 只滤结果：%+v", onlyFile.Report)
	}
	if filepath.Base(onlyFile.Report.Items[0].Path) != "z.txt" {
		t.Fatalf("item=%+v", onlyFile.Report.Items[0])
	}
	assertNoBase(t, onlyFile.Report, "inner.txt")
	assertNoBase(t, onlyFile.Report, "blank.txt")
	assertNoBase(t, onlyFile.Report, "empty")
}

func TestScanMaxDepthZeroIsDirectChildren(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(filepath.Join(root, "empty"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "sub", "inner.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	zero := 0
	out := Scan(context.Background(), ScanRequest{Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &zero})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	assertCounts(t, out.Report)
	got := itemKindByBase(out.Report)
	if got["z.txt"] != KindFile || got["empty"] != KindDir {
		t.Fatalf("深度 0 应包含根下直接项，而不是只含起始点：%+v", out.Report.Items)
	}
	if _, ok := got["inner.txt"]; ok {
		t.Fatalf("深度 0 不应下钻：%+v", out.Report.Items)
	}
	if _, ok := got["sub"]; ok {
		t.Fatalf("非空的直接子目录不应报空：%+v", out.Report.Items)
	}
	// 直接子目录仍要判断是否为空，但其子树不再访问。
	if out.Report.VisitedFiles != 1 {
		t.Fatalf("不应访问更深层文件 visited files=%d", out.Report.VisitedFiles)
	}
}

func TestScanDepthBoundaryCountsPhysicalEntries(t *testing.T) {
	root := t.TempDir()
	for _, dir := range []string{"空", "隐藏", "排除", "子目录/下层"} {
		if err := os.MkdirAll(filepath.Join(root, dir), 0o755); err != nil {
			t.Fatal(err)
		}
	}
	for _, path := range []string{"隐藏/.hidden", "排除/skip.txt"} {
		if err := os.WriteFile(filepath.Join(root, path), nil, 0o600); err != nil {
			t.Fatal(err)
		}
	}
	zero := 0
	out := Scan(t.Context(), ScanRequest{Roots: []string{root}, MaxDepth: &zero, Kinds: AllKinds(), Exclude: []string{"skip.txt", "下层"}})
	if out.ExitCode != ExitOK || out.Report == nil {
		t.Fatalf("检查失败：%+v", out)
	}
	report := out.Report
	if len(report.Items) != 1 || report.Items[0].Path != filepath.Join(root, "空") ||
		report.EmptyDirs != 1 || report.VisitedFiles != 0 || report.VisitedDirs != 5 {
		t.Fatalf("边界目录按实际条目判空，不访问下层：%+v", report)
	}
}

func TestScanDepthBoundaryLinksAndErrorOrder(t *testing.T) {
	root := t.TempDir()
	for _, name := range []string{"z", "a"} {
		dir := filepath.Join(root, name)
		if err := os.Mkdir(dir, 0o755); err != nil {
			t.Fatal(err)
		}
		if !makeDirLink(t, filepath.Join(dir, "回环"), root) {
			t.Skip("本机无法创建目录链接或 junction")
		}
	}

	req := ScanRequest{Roots: []string{root}, Kinds: AllKinds(), Follow: true, MaxDepth: new(int)}
	out := Scan(t.Context(), req)
	if out.ExitCode != ExitOK || out.Report == nil || len(out.Report.Items) != 0 ||
		out.Report.SkippedLinks != 0 || out.Report.VisitedDirs != 3 {
		t.Fatalf("边界内有链接应判非空，且不跟随链接：%+v", out.Report)
	}

	req.MaxDepth = nil
	out = Scan(t.Context(), req)
	if out.ExitCode != ExitPartial || out.Report == nil || len(out.Report.Errors) != 2 {
		t.Fatalf("完整遍历应报告两个祖先环：%+v", out)
	}
	for i, name := range []string{"a", "z"} {
		e := out.Report.Errors[i]
		if e.Code != CodeSymlinkLoop || e.Path != filepath.Join(root, name, "回环") {
			t.Fatalf("应按名称顺序报告环：%+v", out.Report.Errors)
		}
	}
}

func BenchmarkScanDepthBoundary(b *testing.B) {
	for _, width := range []int{1, 512} {
		b.Run(strconv.Itoa(width), func(b *testing.B) {
			root := b.TempDir()
			sub := filepath.Join(root, "边界")
			if err := os.Mkdir(sub, 0o755); err != nil {
				b.Fatal(err)
			}
			for i := range width {
				if err := os.WriteFile(filepath.Join(sub, strconv.Itoa(i)), nil, 0o600); err != nil {
					b.Fatal(err)
				}
			}
			zero := 0
			req := ScanRequest{Roots: []string{root}, MaxDepth: &zero, Kinds: AllKinds()}
			b.ReportAllocs()
			for b.Loop() {
				out := Scan(b.Context(), req)
				if out.ExitCode != ExitOK || len(out.Report.Items) != 0 || out.Report.VisitedDirs != 2 {
					b.Fatalf("检查结果不符：%+v", out)
				}
			}
		})
	}
}

func TestScanExcludePruneRootAndPhysicalEmpty(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "build", "nested"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "build", "nested", "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "keep.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	only := filepath.Join(root, "only-excluded")
	if err := os.Mkdir(only, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(only, "gone.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}

	out := Scan(context.Background(), ScanRequest{
		Roots:   []string{root},
		Kinds:   AllKinds(),
		Exclude: []string{"build", "*.txt"},
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	if len(out.Report.Items) != 0 {
		t.Fatalf("被排除的文件、被剪枝的子树、只含被排除条目的目录都不应变成空项：%+v", out.Report.Items)
	}
	if out.Report.VisitedFiles != 0 {
		t.Fatalf("被排除文件不应计入访问：files=%d", out.Report.VisitedFiles)
	}

	// 扫描根自身不参与 glob，即使模式等于根目录名。
	emptyRoot := t.TempDir()
	out = Scan(context.Background(), ScanRequest{
		Roots:   []string{emptyRoot},
		Kinds:   AllKinds(),
		Exclude: []string{filepath.Base(emptyRoot)},
	})
	if out.ExitCode != ExitOK || len(out.Report.Items) != 1 || out.Report.Items[0].Path != emptyRoot || out.Report.Items[0].Kind != KindDir {
		t.Fatalf("排除模式不应丢掉扫描根：%+v", out.Report)
	}

	// 大小写敏感：Build 不排除 build。
	caseRoot := t.TempDir()
	if err := os.Mkdir(filepath.Join(caseRoot, "build"), 0o755); err != nil {
		t.Fatal(err)
	}
	out = Scan(context.Background(), ScanRequest{
		Roots:   []string{caseRoot},
		Kinds:   AllKinds(),
		Exclude: []string{"Build"},
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d", out.ExitCode)
	}
	assertCounts(t, out.Report)
	if itemKindByBase(out.Report)["build"] != KindDir {
		t.Fatalf("排除应大小写敏感：%+v", out.Report.Items)
	}

	sepRoot := depthTree(t)
	out = Scan(context.Background(), ScanRequest{
		Roots:   []string{sepRoot},
		Kinds:   AllKinds(),
		Exclude: []string{`nested\inner.txt`},
	})
	got := itemKindByBase(out.Report)
	if _, ok := got["inner.txt"]; ok {
		t.Fatalf("反斜杠模式应命中并排除：%+v", out.Report.Items)
	}
	if got["z.txt"] != KindFile || got["hole"] != KindDir {
		t.Fatalf("未命中项应保留：%+v", out.Report.Items)
	}
}

func TestScanLinkDoesNotMakeParentEmpty(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	root := filepath.Join(base, "root")
	if err := os.Mkdir(root, 0o755); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "via")
	if !makeDirLink(t, link, real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	if len(out.Report.Items) != 0 {
		t.Fatalf("只含目录链接的目录不是空目录，缺省也不跟随：%+v", out.Report.Items)
	}

	out = scanFollow(root)
	if out.ExitCode != ExitOK || out.Report.EmptyDirs != 1 || out.Report.EmptyFiles != 0 {
		t.Fatalf("-L 应只列出空的链接目录：%+v", out.Report)
	}
	assertCounts(t, out.Report)
	if filepath.Base(out.Report.Items[0].Path) != "via" {
		t.Fatalf("展示路径应保留链接名：%q", out.Report.Items[0].Path)
	}
	if out.Report.Items[0].Path == real {
		t.Fatalf("不应改写成目标路径：%q", out.Report.Items[0].Path)
	}
}

func TestScanFileSymlinkNeverListed(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "outside.txt")
	if err := os.WriteFile(real, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	root := filepath.Join(base, "root")
	if err := os.Mkdir(root, 0o755); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "link")
	if err := os.Symlink(real, link); err != nil {
		t.Skipf("本机无法创建文件符号链接：%v", err)
	}

	for _, follow := range []bool{false, true} {
		req := ScanRequest{Roots: []string{root}, Kinds: AllKinds(), Follow: follow}
		out := Scan(context.Background(), req)
		if out.ExitCode != ExitOK {
			t.Fatalf("follow=%v exit=%d %+v", follow, out.ExitCode, out)
		}
		assertCounts(t, out.Report)
		if len(out.Report.Items) != 0 {
			t.Fatalf("follow=%v 文件链接不应报成空文件，父目录也不应因此变空：%+v", follow, out.Report.Items)
		}
		if out.Report.SkippedLinks < 1 {
			t.Fatalf("follow=%v 应跳过文件链接", follow)
		}
	}
}

func TestScanFollowLexicalDepthAndExclude(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(real, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	root := filepath.Join(base, "root")
	if err := os.Mkdir(root, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "top.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "via-link")
	if !makeDirLink(t, link, real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	zero := 0
	out := Scan(context.Background(), ScanRequest{
		Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &zero, Follow: true,
	})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	got := itemKindByBase(out.Report)
	if got["top.txt"] != KindFile {
		t.Fatalf("深度 0 应含直接空文件：%+v", out.Report.Items)
	}
	if _, ok := got["z.txt"]; ok {
		t.Fatalf("链接内文件深度为 1，--max-depth 0 不应列出：%+v", out.Report.Items)
	}

	out = Scan(context.Background(), ScanRequest{
		Roots: []string{root}, Kinds: AllKinds(), Follow: true, Exclude: []string{"via-link"},
	})
	assertCounts(t, out.Report)
	got = itemKindByBase(out.Report)
	if got["top.txt"] != KindFile {
		t.Fatalf("排除链接后应保留其他空文件：%+v", out.Report.Items)
	}
	if _, ok := got["z.txt"]; ok {
		t.Fatalf("被排除的目录链接不应跟随：%+v", out.Report.Items)
	}

	one := 1
	out = Scan(context.Background(), ScanRequest{
		Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &one, Follow: true,
	})
	want := filepath.Join(root, "via-link", "z.txt")
	found := false
	for _, it := range out.Report.Items {
		if it.Path == filepath.Join(real, "z.txt") {
			t.Fatalf("展示路径不应换成目标真实路径：%+v", out.Report.Items)
		}
		if it.Path == want && it.Kind == KindFile {
			found = true
		}
	}
	if !found {
		t.Fatalf("应保留词法路径 %q，实际 %+v", want, out.Report.Items)
	}
	assertCounts(t, out.Report)
}

func TestScanSiblingLinksAreNotACycle(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(real, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	root := filepath.Join(base, "root")
	if err := os.MkdirAll(filepath.Join(root, "a"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "b"), 0o755); err != nil {
		t.Fatal(err)
	}
	if !makeDirLink(t, filepath.Join(root, "a", "link"), real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}
	if !makeDirLink(t, filepath.Join(root, "b", "link"), real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	out := scanFollow(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("兄弟链接指向同一目标不是环：%+v", out)
	}
	assertCounts(t, out.Report)
	wantA := filepath.Join(root, "a", "link", "z.txt")
	wantB := filepath.Join(root, "b", "link", "z.txt")
	got := map[string]string{}
	for _, it := range out.Report.Items {
		got[it.Path] = it.Kind
	}
	if got[wantA] != KindFile || got[wantB] != KindFile || len(out.Report.Items) != 2 {
		t.Fatalf("应各保留词法路径各列一次：%+v", out.Report.Items)
	}
	for _, e := range out.Report.Errors {
		if e.Code == CodeSymlinkLoop {
			t.Fatalf("DAG 不应报环：%+v", out.Report.Errors)
		}
	}
}

func TestScanAncestorCycleKeepsLexicalPath(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	sub := filepath.Join(root, "sub")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	loop := filepath.Join(sub, "loop")
	if !makeDirLink(t, loop, root) {
		t.Skip("本机无法创建指向祖先的目录链接，跳过")
	}

	out := scanFollow(root)
	if out.ExitCode != ExitPartial || out.Err == nil || out.Err.Code != CodePartialFailure {
		t.Fatalf("祖先环应部分失败：%+v", out)
	}
	assertCounts(t, out.Report)
	if out.Report.EmptyFiles != 1 || filepath.Base(out.Report.Items[0].Path) != "z.txt" {
		t.Fatalf("非环空文件仍应列出一次：%+v", out.Report.Items)
	}
	want := filepath.Join(root, "sub", "loop")
	loops := 0
	for _, e := range out.Report.Errors {
		if e.Code == CodeSymlinkLoop {
			loops++
			if e.Path != want {
				t.Fatalf("环的路径应是词法链接 %q，实际 %q", want, e.Path)
			}
		}
	}
	if loops != 1 {
		t.Fatalf("应恰好一条 symlink_loop：%+v", out.Report.Errors)
	}
}

func TestScanTopLevelDirLink(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(real, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(base, "linkroot")
	if !makeDirLink(t, link, real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	out := scanAll(link)
	if out.ExitCode != ExitOK || len(out.Report.Items) != 0 || len(out.Report.Errors) != 0 {
		t.Fatalf("顶层目录链接缺省应跳过：%+v", out)
	}

	out = scanFollow(link)
	if out.ExitCode != ExitOK {
		t.Fatalf("-L 顶层目录链接 exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	want := filepath.Join(link, "z.txt")
	if len(out.Report.Items) != 1 || out.Report.Items[0].Path != want || out.Report.Items[0].Kind != KindFile {
		t.Fatalf("应沿链接根保留词法路径 %q，实际 %+v", want, out.Report.Items)
	}
}

func TestScanBrokenLinkPartial(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	holder := filepath.Join(root, "holder")
	if err := os.Mkdir(holder, 0o755); err != nil {
		t.Fatal(err)
	}
	missing := filepath.Join(root, "missing-target")
	broken := filepath.Join(holder, "broken")
	if err := os.Symlink(missing, broken); err != nil {
		t.Skipf("本机无法创建悬空符号链接：%v", err)
	}

	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("缺省不应因悬空链接失败：%+v", out)
	}
	assertCounts(t, out.Report)
	if out.Report.EmptyFiles != 1 || out.Report.EmptyDirs != 0 {
		t.Fatalf("悬空链接仍占目录项：%+v", out.Report.Items)
	}
	assertNoBase(t, out.Report, "broken")
	assertNoBase(t, out.Report, "holder")

	out = scanFollow(root)
	if out.ExitCode != ExitPartial {
		t.Fatalf("-L 悬空链接应部分失败：%+v", out)
	}
	assertCounts(t, out.Report)
	if out.Report.EmptyFiles != 1 {
		t.Fatalf("已发现空文件仍应列出：%+v", out.Report.Items)
	}
	assertNoBase(t, out.Report, "broken")
	assertNoBase(t, out.Report, "holder")
	if len(out.Report.Errors) == 0 {
		t.Fatal("应记录悬空链接错误")
	}
}
