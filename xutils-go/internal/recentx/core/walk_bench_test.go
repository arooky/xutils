package core

import (
	"fmt"
	"os"
	"path/filepath"
	"testing"
)

// 固定文件数量和 Top K，准备夹具与清理不计入扫描耗时。B/op 是累计分配量。
func BenchmarkScanDirectory(b *testing.B) {
	for _, tc := range []struct {
		name         string
		width, depth int
	}{{"normal", 40, 1}, {"wide", 12288, 1}, {"deep", 12, 72}} {
		b.Run(tc.name, func(b *testing.B) {
			root := b.TempDir()
			dir := root
			for level := 0; level < tc.depth; level++ {
				if level > 0 {
					dir = filepath.Join(dir, "d")
					if err := os.Mkdir(dir, 0700); err != nil {
						b.Fatal(err)
					}
				}
				for n := tc.width - 1; n >= 0; n-- {
					if err := os.WriteFile(filepath.Join(dir, fmt.Sprintf("file-%05d.txt", n)), nil, 0600); err != nil {
						b.Fatal(err)
					}
				}
			}
			k := 7
			req := ScanRequest{Root: root, Top: &k}
			b.ReportAllocs()
			for b.Loop() {
				out := Scan(b.Context(), req)
				if out.ExitCode != 0 || out.Report.Count != k || out.Report.VisitedFiles != tc.width*tc.depth {
					b.Fatalf("遍历或截断错误：%+v", out)
				}
			}
		})
	}
}
