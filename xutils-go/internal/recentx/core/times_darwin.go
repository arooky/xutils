//go:build darwin

package core

import (
	"io/fs"
	"syscall"
	"time"
)

// fileTimes 从 stat_t 读出 mtime / atime / ctime（inode 变更，不是 birth）。
func fileTimes(info fs.FileInfo) (mtime, atime, ctime time.Time) {
	mtime = info.ModTime()
	atime = mtime
	ctime = mtime
	st, ok := info.Sys().(*syscall.Stat_t)
	if !ok {
		return
	}
	mtime = timespecToTime(st.Mtimespec)
	atime = timespecToTime(st.Atimespec)
	ctime = timespecToTime(st.Ctimespec)
	return
}

func timespecToTime(ts syscall.Timespec) time.Time {
	return time.Unix(ts.Sec, ts.Nsec).UTC()
}
