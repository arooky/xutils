package output

import (
	"fmt"
	"io"
	"strconv"
	"unicode"

	"github.com/xutils/xutils-go/internal/core"
)

// safeFilePath 保留可读路径，对控制字符、方向控制等非图形字符使用 Go 字面量转义。
// 只用于新增榜单，JSON 保留原始模型字符串，旧汇总的路径格式不变。
func safeFilePath(path string) string {
	for _, r := range path {
		if !unicode.IsGraphic(r) {
			return strconv.QuoteToGraphic(path)
		}
	}
	return path
}

func writeTopFiles(w io.Writer, report *core.TopFilesReport, opts HumanOptions) error {
	if _, err := fmt.Fprintf(w, "文件榜单（排序指标：%s，最多 %d 项）\nbytes\tallocated_bytes\tpath\n", report.RankBy, report.Limit); err != nil {
		return err
	}
	for _, entry := range report.Entries {
		bytes, allocated := core.FormatBytes(entry.Bytes), core.FormatBytes(entry.AllocatedBytes)
		if opts.Bytes {
			bytes, allocated = strconv.FormatInt(entry.Bytes, 10), strconv.FormatInt(entry.AllocatedBytes, 10)
		}
		if opts.Color {
			bytes, allocated = colorize(bytes, entry.Bytes), colorize(allocated, entry.AllocatedBytes)
		}
		if _, err := fmt.Fprintf(w, "%s\t%s\t%s\n", bytes, allocated, safeFilePath(entry.Path)); err != nil {
			return err
		}
	}
	return nil
}
