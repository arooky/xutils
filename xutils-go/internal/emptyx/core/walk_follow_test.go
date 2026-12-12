package core

import (
	"context"
	"os"
	"path/filepath"
	"testing"
)

func scanFollow(roots ...string) Outcome {
	return Scan(context.Background(), ScanRequest{Roots: roots, Kinds: AllKinds(), Follow: true})
}

func TestTrailingSeparatorRootLink(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	link := filepath.Join(base, "link")
	if err := os.Mkdir(real, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(real, "zero"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	if !makeDirLink(t, link, real) {
		t.Fatal("无法建立根目录链接夹具")
	}
	for _, suffix := range []string{string(filepath.Separator), "///"} {
		root := link + suffix
		out := scanAll(root)
		if out.ExitCode != ExitOK || out.Report == nil || len(out.Report.Items) != 0 || out.Report.VisitedDirs != 0 ||
			out.Report.SkippedLinks != 1 || len(out.Report.SkippedPaths) != 1 || out.Report.SkippedPaths[0] != root {
			t.Errorf("默认不应进入 %q，退出码=%d 报告=%+v", root, out.ExitCode, out.Report)
		}
		out = scanFollow(root)
		want := Item{Path: filepath.Join(link, "zero"), Kind: KindFile}
		if out.ExitCode != ExitOK || out.Report == nil || len(out.Report.Items) != 1 || out.Report.Items[0] != want || out.Report.Roots[0] != root {
			t.Errorf("-L 应按词法路径进入 %q，退出码=%d 报告=%+v", root, out.ExitCode, out.Report)
		}
	}
}

func TestScanFollowEntersDirLink(t *testing.T) {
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
	link := filepath.Join(root, "via-link")
	if !makeDirLink(t, link, real) {
		t.Skip("本机无法创建目录链接/junction，跳过")
	}

	noFollow := scanAll(root)
	if noFollow.ExitCode != ExitOK {
		t.Fatalf("缺省 exit=%d %+v", noFollow.ExitCode, noFollow)
	}
	for _, it := range noFollow.Report.Items {
		if filepath.Base(it.Path) == "z.txt" {
			t.Fatalf("缺省不应进入目录链接：%+v", noFollow.Report.Items)
		}
	}
	if noFollow.Report.Follow {
		t.Fatalf("缺省 follow 应为 false")
	}

	out := scanFollow(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("-L exit=%d err=%v", out.ExitCode, out.Err)
	}
	if !out.Report.Follow {
		t.Fatalf("Follow=true 应回显")
	}
	found := false
	for _, it := range out.Report.Items {
		if it.Kind == KindFile && filepath.Base(it.Path) == "z.txt" {
			found = true
			if filepath.Base(filepath.Dir(it.Path)) != "via-link" {
				t.Fatalf("展示路径应走链接前缀：%q", it.Path)
			}
		}
	}
	if !found {
		t.Fatalf("-L 应列出 via-link 下空文件：%+v", out.Report.Items)
	}
}

func TestScanFollowSiblingDAG(t *testing.T) {
	base := t.TempDir()
	real := filepath.Join(base, "real")
	if err := os.Mkdir(real, 0o755); err != nil {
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
		t.Fatalf("DAG 应退出 0，得到 %d %+v", out.ExitCode, out)
	}
	dirs := 0
	for _, it := range out.Report.Items {
		if it.Kind == KindDir && filepath.Base(it.Path) == "link" {
			dirs++
		}
	}
	if dirs != 2 {
		t.Fatalf("兄弟链接应各列一次空目录，实际 items=%+v", out.Report.Items)
	}
	for _, e := range out.Report.Errors {
		if e.Code == CodeSymlinkLoop {
			t.Fatalf("DAG 汇聚不是环：%+v", out.Report.Errors)
		}
	}
}

func TestScanFollowAncestorCycle(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(filepath.Join(root, "z.txt"), nil, 0o644); err != nil {
		t.Fatal(err)
	}
	sub := filepath.Join(root, "sub")
	if err := os.Mkdir(sub, 0o755); err != nil {
		t.Fatal(err)
	}
	if !makeDirLink(t, filepath.Join(sub, "loop"), root) {
		t.Skip("本机无法创建指向祖先的目录链接，跳过")
	}

	out := scanFollow(root)
	if out.ExitCode != ExitPartial {
		t.Fatalf("祖先环应退出 1，得到 %d %+v", out.ExitCode, out)
	}
	loops := 0
	for _, e := range out.Report.Errors {
		if e.Code == CodeSymlinkLoop {
			loops++
		}
	}
	if loops != 1 {
		t.Fatalf("应恰好一条 symlink_loop：%+v", out.Report.Errors)
	}
	foundFile := false
	for _, it := range out.Report.Items {
		if filepath.Base(it.Path) == "z.txt" {
			foundFile = true
		}
	}
	if !foundFile {
		t.Fatalf("非环空文件仍应列出：%+v", out.Report.Items)
	}
}

func TestScanFollowFileSymlinkStillSkipped(t *testing.T) {
	root := t.TempDir()
	target := filepath.Join(root, "z.txt")
	if err := os.WriteFile(target, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(root, "link")
	if err := os.Symlink(target, link); err != nil {
		t.Skipf("本机无法创建文件符号链接：%v", err)
	}
	out := scanFollow(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	for _, it := range out.Report.Items {
		if filepath.Base(it.Path) == "link" {
			t.Fatalf("-L 仍不应把文件符号链接报成空项：%+v", out.Report.Items)
		}
	}
}
