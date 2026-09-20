//go:build unix

package core

import (
	"os"
	"syscall"
	"time"
)

func trySetAtimeMtime(path string, atime, mtime time.Time) bool {
	ts := []syscall.Timespec{
		{Sec: atime.Unix(), Nsec: atime.UnixNano() % 1e9},
		{Sec: mtime.Unix(), Nsec: mtime.UnixNano() % 1e9},
	}
	if err := syscall.UtimesNano(path, ts); err != nil {
		return false
	}
	return timesMatch(path, &mtime, &atime, nil)
}

func trySetCtime(path string, _ time.Time) bool {
	// Unix ctime 不能用 utimes 写入；chmod 会推高 inode ctime。
	if err := os.Chmod(path, 0o644); err != nil {
		return false
	}
	return true
}
