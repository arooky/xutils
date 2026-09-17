//go:build !windows

package core

import (
	"io/fs"
	"os"
)

// isSkippedLink Unix 上跳过符号链接，不跟随、不报为空项。
func isSkippedLink(info fs.FileInfo, path string) bool {
	_ = path
	return info.Mode()&os.ModeSymlink != 0
}
