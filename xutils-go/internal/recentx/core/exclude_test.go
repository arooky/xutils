package core

import (
	"path/filepath"
	"runtime"
	"testing"
)

func TestMatchExclude(t *testing.T) {
	if !MatchExclude("build", "build", []string{"build"}) {
		t.Fatal("裸名应命中")
	}
	if !MatchExclude(filepath.Join("sub", "build"), "build", []string{"build"}) {
		t.Fatal("任意深度裸名应命中")
	}
	if !MatchExclude("a.txt", "a.txt", []string{"*.txt"}) {
		t.Fatal("*.txt 应命中裸名")
	}
	if MatchExclude(filepath.Join("sub", "a.go"), "a.go", []string{"*.txt"}) {
		t.Fatal("*.txt 不应命中 .go")
	}
	if !MatchExclude(filepath.Join("sub", "deep"), "deep", []string{"sub/deep"}) {
		t.Fatal("相对路径 pattern 应在分隔符归一后命中")
	}
	if MatchExclude("build", "build", []string{"Build"}) {
		t.Fatal("排除匹配须大小写敏感")
	}
	if !MatchExclude("a.txt", "a.txt", []string{"*.go", "*.txt"}) {
		t.Fatal("多 pattern 应为 OR")
	}
}

func TestValidateExclude(t *testing.T) {
	if err := ValidateExclude("build"); err != nil {
		t.Fatal(err)
	}
	if err := ValidateExclude("*.txt"); err != nil {
		t.Fatal(err)
	}
	if err := ValidateExclude(""); err == nil || err.Code != CodeInvalidExclude {
		t.Fatalf("空模式：%v", err)
	}
	if err := ValidateExclude("["); err == nil || err.Code != CodeInvalidExclude {
		t.Fatalf("非法 glob：%v", err)
	}
}

func TestFileDepthHelpers(t *testing.T) {
	root := filepath.Join("tmp", "root")
	if fileDepth(root, filepath.Join(root, "a.txt")) != 0 {
		t.Fatal("顶层文件深度应为 0")
	}
	if fileDepth(root, filepath.Join(root, "sub", "b.txt")) != 1 {
		t.Fatal("一层文件深度应为 1")
	}
	if filesInDirDepth(root, root) != 0 {
		t.Fatal("根目录内文件深度应为 0")
	}
	if filesInDirDepth(root, filepath.Join(root, "sub")) != 1 {
		t.Fatal("sub 内文件深度应为 1")
	}
}

func TestMatchExcludeWindowsSlash(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 覆盖 / 与 \\")
	}
	rel := filepath.Join("sub", "file.txt")
	if !MatchExclude(rel, "file.txt", []string{"sub/file.txt"}) {
		t.Fatalf("正斜杠 pattern 应匹配 %q", rel)
	}
	if !MatchExclude(rel, "file.txt", []string{`sub\file.txt`}) {
		t.Fatalf("反斜杠 pattern 应匹配 %q", rel)
	}
}
