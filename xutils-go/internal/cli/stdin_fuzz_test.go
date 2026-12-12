package cli

import (
	"slices"
	"strings"
	"testing"
	"testing/iotest"
)

// FuzzStdinPaths 只解析路径清单。限制单例与记录总量，不对任意生成的路径做 I/O。
func FuzzStdinPaths(f *testing.F) {
	for _, seed := range []string{
		"", ".\n", "\uFEFFsamples/fixtures/tree\r\nsamples/fixtures/tree/src/main.cpp\r\n",
		"tree/a.txt\n\ntree/sub/deep/d.txt", "中文 文件.txt\x00子目录/数据\n换行\x00",
		"tree\\a.txt\x00\x00tree\\other\\e.txt", "\x00", "\r\r\n", "\xff\xfe", "tree/a.txt\r\r\n",
	} {
		f.Add(seed)
	}
	f.Fuzz(func(t *testing.T, raw string) {
		if len(raw) > 16<<10 {
			return
		}
		for _, nul := range []bool{false, true} {
			sep := "\n"
			if nul {
				sep = "\x00"
			}
			var want []string
			// 按完整字节串切分作为参照，验证分块读取下的终止符、空记录和内容。
			for i, part := range strings.Split(strings.TrimSuffix(raw, sep), sep) {
				if raw == "" {
					break
				}
				if !nul {
					part = strings.TrimSuffix(part, "\r")
					if i == 0 {
						part = strings.TrimPrefix(part, utf8BOM)
					}
					if strings.TrimSpace(part) == "" {
						continue
					}
				}
				want = append(want, part)
			}
			got, err := readStdinPaths(iotest.DataErrReader(iotest.HalfReader(strings.NewReader(raw))), nul)
			if err != nil || !slices.Equal(got, want) {
				t.Fatalf("清单不一致：NUL=%t 实际=%q 期望=%q err=%v", nul, got, want, err)
			}
		}
	})
}
