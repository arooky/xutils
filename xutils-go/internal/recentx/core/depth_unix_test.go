//go:build unix

package core

import (
	"context"
	"path/filepath"
	"slices"
	"testing"
)

func TestNativeBackslashDepth(t *testing.T) {
	root := t.TempDir()
	file := filepath.Join(root, "a\\b")
	child := filepath.Join(root, "c\\d", "x\\y")
	writeFile(t, file, "")
	writeFile(t, child, "")
	writeFile(t, filepath.Join(root, "c\\d", "deeper", "file"), "")
	for _, tc := range []struct {
		depth   int
		exclude []string
		want    []string
	}{
		{0, nil, []string{file}},
		{1, nil, []string{file, child}},
		{1, []string{"c/d"}, []string{file}},
		{1, []string{"a\\b"}, []string{child}},
	} {
		out := Scan(context.Background(), ScanRequest{Root: root, MaxDepth: &tc.depth, Exclude: tc.exclude})
		if out.ExitCode != 0 || out.Report.Count != len(tc.want) || out.Report.VisitedFiles != len(tc.want) {
			t.Errorf("深度 %d 排除 %q 应得 %q，实际 %+v，错误 %v", tc.depth, tc.exclude, tc.want, out.Report, out.Err)
			continue
		}
		for _, f := range out.Report.Files {
			if !slices.Contains(tc.want, f.Path) {
				t.Errorf("未预期的路径：%q", f.Path)
			}
		}
	}
}
