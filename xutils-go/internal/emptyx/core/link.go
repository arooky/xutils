//go:build !windows

package core

import (
	"fmt"
	"io/fs"
	"os"
	"syscall"
)

// 与 os.ReadDir 一样只打开目录，防止目录被换成管道后阻塞。
const directoryFlag = syscall.O_DIRECTORY

// dirKey 是目录目标的唯一标识，供 --follow 祖先链判环。
type dirKey string

// isSkippedLink Unix 上跳过符号链接，不跟随、不报为空项。
func isSkippedLink(info fs.FileInfo, path string) bool {
	_ = path
	return info.Mode()&os.ModeSymlink != 0
}

// dirID 返回目录的唯一标识（dev + inode）。syscall.Stat 跟随符号链接，用于祖先链判环。
func dirID(path string) (dirKey, bool) {
	var st syscall.Stat_t
	if err := syscall.Stat(path, &st); err != nil {
		return "", false
	}
	return dirKey(fmt.Sprintf("%d:%d", st.Dev, st.Ino)), true
}
