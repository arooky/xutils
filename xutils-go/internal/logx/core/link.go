//go:build !windows

package core

import (
	"io/fs"
	"os"
)

// isSkippedLink 递归时跳过符号链接：不进入目录链接，也不把文件链接当普通文件。
func isSkippedLink(info fs.FileInfo) bool {
	return info.Mode()&os.ModeSymlink != 0
}
