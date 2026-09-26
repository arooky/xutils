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
	mtime = filetimeToTime(d.LastWriteTime)
	atime = filetimeToTime(d.LastAccessTime)
	ctime = filetimeToTime(d.CreationTime)
	return
}

// filetimeToTime 把 FILETIME（自 1601-01-01 UTC 起的 100ns）转成 UTC。
// 按秒和余数拆开，避免把整段间隔乘进 int64 纳秒后回绕。
func filetimeToTime(ft syscall.Filetime) time.Time {
	const ticksPerSec = uint64(10_000_000)
	const unixEpochTicks = uint64(116444736000000000)
	ticks := uint64(ft.HighDateTime)<<32 | uint64(ft.LowDateTime)
	if ticks >= unixEpochTicks {
		delta := ticks - unixEpochTicks
		return time.Unix(int64(delta/ticksPerSec), int64((delta%ticksPerSec)*100)).UTC()
	}
	delta := unixEpochTicks - ticks
	return time.Unix(-int64(delta/ticksPerSec), -int64((delta%ticksPerSec)*100)).UTC()
}
