package output

import (
	"bufio"
	"io"

	"github.com/xutils/xutils-go/internal/recentx/core"
)

// WriteZero 用 NUL 分隔完整路径，保留路径中的原始字节。
func WriteZero(w io.Writer, report *core.RecentReport) error {
	buf := bufio.NewWriter(w)
	for _, file := range report.Files {
		path := file.Path
		if path == "-" {
			path = "./-"
		}
		if _, err := buf.WriteString(path); err != nil {
			return err
		}
		if err := buf.WriteByte(0); err != nil {
			return err
		}
	}
	return buf.Flush()
}
