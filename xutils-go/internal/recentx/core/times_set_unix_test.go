//go:build unix

package core

import (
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

func trySetCtime(string, time.Time) bool {
	// ctime 由内核在元数据变更时更新，不能写成调用方给出的时刻，也不是 birth time。
	return false
}
