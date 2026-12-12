//go:build !windows

package core

import (
	"io/fs"
	"syscall"
)

// allocatedSize 返回 path 的磁盘占用（allocated size）：st_blocks * 512（POSIX，文档 §5.2）。
// 优先从已有 FileInfo.Sys() 取 Stat_t，避免额外 stat；取不到时回退 apparent。
func allocatedSize(path string, info fs.FileInfo) int64 {
	_ = path
	if st, ok := info.Sys().(*syscall.Stat_t); ok {
		return st.Blocks * 512
	}
	return info.Size()
}

// Unix 的 Lstat 已经提供链接自身的块数。
func linkAllocatedSize(path string, info fs.FileInfo) int64 {
	return allocatedSize(path, info)
}
