package core

import (
	"path/filepath"
	"runtime"
	"testing"
)

func TestMatchExclude(t *testing.T) {
	if !MatchExclude("build", "build", []string{"build"}) {
		t.Fatal("裸名 build 应命中")
	}
	if !MatchExclude(filepath.Join("sub", "build"), "build", []string{"build"}) {
		t.Fatal("任意深度裸名 build 应命中")
	}
	if !MatchExclude("a.txt", "a.txt", []string{"*.txt"}) {
		t.Fatal("*.txt 应命中 a.txt")
	}
	if MatchExclude(filepath.Join("sub", "a.go"), "a.go", []string{"*.txt"}) {
		t.Fatal("*.txt 不应命中 a.go")
	}
	if !MatchExclude(filepath.Join("sub", "deep"), "deep", []string{"sub/deep"}) {
		t.Fatal("相对路径 sub/deep 应命中")
	}
	if MatchExclude("build", "build", []string{"Build"}) {
		t.Fatal("排除应大小写敏感")
	}
	if !MatchExclude("a.txt", "a.txt", []string{"*.go", "*.txt"}) {
		t.Fatal("多 pattern OR 应命中")
	}
}

func TestValidateExclude(t *testing.T) {
	if err := ValidateExclude("build"); err != nil {
		t.Fatalf("合法 glob：%v", err)
	}
	if err := ValidateExclude("*.txt"); err != nil {
		t.Fatalf("合法 *.txt：%v", err)
	}
	if err := ValidateExclude(""); err == nil || err.Code != CodeInvalidExclude {
		t.Fatalf("空模式应 invalid_exclude：%v", err)
	}
	if err := ValidateExclude("["); err == nil || err.Code != CodeInvalidExclude {
		t.Fatalf("非法 glob 应 invalid_exclude：%v", err)
	}
}

func TestParseMaxDepth(t *testing.T) {
	if err := ParseMaxDepth(0); err != nil {
		t.Fatalf("0 合法：%v", err)
	}
	if err := ParseMaxDepth(1); err != nil {
		t.Fatalf("1 合法：%v", err)
	}
	if err := ParseMaxDepth(-1); err == nil || err.Code != CodeInvalidMaxDepth {
		t.Fatalf("负值应 invalid_max_depth：%v", err)
	}
}

func TestMatchExcludeWindowsSlash(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("仅 Windows 覆盖 \\ 归一")
	}
	rel := filepath.Join("sub", "file.txt")
	if !MatchExclude(rel, "file.txt", []string{"sub/file.txt"}) {
		t.Fatalf("正斜杠 pattern 应匹配 %q", rel)
	}
	if !MatchExclude(rel, "file.txt", []string{`sub\file.txt`}) {
		t.Fatalf("反斜杠 pattern 应匹配 %q", rel)
	}
}

func TestNodeDepth(t *testing.T) {
	root := filepath.FromSlash("r")
	if nodeDepth(root, root) != 0 {
		t.Fatal("根深度应为 0")
	}
	if nodeDepth(root, filepath.Join(root, "a.txt")) != 0 {
		t.Fatal("顶层文件深度应为 0")
	}
	if nodeDepth(root, filepath.Join(root, "sub", "a.txt")) != 1 {
		t.Fatal("sub/a.txt 深度应为 1")
	}
	if childDepth(root, root) != 0 {
		t.Fatal("根内直接子项深度应为 0")
	}
	if childDepth(root, filepath.Join(root, "sub")) != 1 {
		t.Fatal("sub 内直接子项深度应为 1")
	}
}
