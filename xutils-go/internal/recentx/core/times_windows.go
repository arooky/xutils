//go:build windows

package core

import (
	"io/fs"
	"syscall"
	"time"
)

// fileTimes 从 Windows 文件属性读出 LastWriteTime / LastAccessTime / CreationTime。
// 文件系统时间是 I/O。Sys() 类型不对时 mtime 回退 ModTime，atime/ctime 回退 mtime。
func fileTimes(info fs.FileInfo) (mtime, atime, ctime time.Time) {
	mtime = info.ModTime()
	atime = mtime
	ctime = mtime
	d, ok := info.Sys().(*syscall.Win32FileAttributeData)
	if !ok {
		return
	}
	mtime = time.Unix(0, d.LastWriteTime.Nanoseconds()).UTC()
	atime = time.Unix(0, d.LastAccessTime.Nanoseconds()).UTC()
	ctime = time.Unix(0, d.CreationTime.Nanoseconds()).UTC()
	return
}
