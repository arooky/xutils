//go:build !windows && !linux && !darwin

package core

import (
	"io/fs"
	"time"
)

// fileTimes 在未单独实现的 Unix 上退回 ModTime。三字段同源，避免无法编译。
func fileTimes(info fs.FileInfo) (mtime, atime, ctime time.Time) {
	mtime = info.ModTime()
	return mtime, mtime, mtime
}
