//go:build !windows

package core

import (
	"context"
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

func TestNativeDepthWithBackslash(t *testing.T) {
	root := t.TempDir()
	top := filepath.Join(root, "a\\b")
	dir := filepath.Join(root, "c\\d")
	if err := os.Mkdir(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	below := filepath.Join(dir, "e\\f")
	for _, p := range []string{top, below} {
		if err := os.WriteFile(p, nil, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	for depth := 0; depth <= 1; depth++ {
		req := ScanRequest{Roots: []string{root}, Kinds: AllKinds(), MaxDepth: &depth}
		out := Scan(context.Background(), req)
		if out.ExitCode != ExitOK || len(out.Report.Items) != depth+1 || out.Report.Items[0].Path != top ||
			(depth == 1 && out.Report.Items[1].Path != below) {
			t.Errorf("反斜杠不能增加深度，深度=%d 结果=%+v", depth, out.Report)
		}
		req.Exclude = []string{"a/b", "c/d"}
		out = Scan(context.Background(), req)
		if out.ExitCode != ExitOK || len(out.Report.Items) != 0 || out.Report.VisitedDirs != 1 {
			t.Errorf("glob 仍归一反斜杠，深度=%d 结果=%+v", depth, out.Report)
		}
	}
	if out := scanAll(top + "/"); out.ExitCode == ExitOK || out.Report != nil {
		t.Fatal("普通文件加尾分隔符不能作为目录访问")
	}
}

func TestDanglingRootWithTrailingSeparator(t *testing.T) {
	base := t.TempDir()
	link := filepath.Join(base, "dangling")
	if err := os.Symlink(filepath.Join(base, "missing"), link); err != nil {
		t.Fatal(err)
	}
	if out := scanAll(link + "/"); out.ExitCode != ExitOK || out.Report.SkippedLinks != 1 || len(out.Report.Items) != 0 {
		t.Fatalf("预检不应访问链接目标，结果=%+v", out)
	}
}

func TestScanFifoNotEmptyFile(t *testing.T) {
	root := t.TempDir()
	fifo := filepath.Join(root, "pipe")
	if err := syscall.Mkfifo(fifo, 0o644); err != nil {
		t.Skipf("本机无法创建 fifo：%v", err)
	}
	out := scanAll(root)
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d %+v", out.ExitCode, out)
	}
	assertCounts(t, out.Report)
	if len(out.Report.Items) != 0 {
		t.Fatalf("fifo 不是普通文件，零字节也不应报空；其父目录也不是空目录：%+v", out.Report.Items)
	}
	if _, err := os.Lstat(fifo); err != nil {
		t.Fatalf("扫描不应删除 fifo：%v", err)
	}
}
