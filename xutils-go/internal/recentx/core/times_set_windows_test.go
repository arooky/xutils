//go:build windows

package core

import (
	"syscall"
	"time"
)

const fileWriteAttributes = 0x00000100

func trySetFileTimes(path string, ctime, atime, mtime *time.Time) error {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return err
	}
	h, err := syscall.CreateFile(
		p,
		fileWriteAttributes,
		syscall.FILE_SHARE_READ|syscall.FILE_SHARE_WRITE|syscall.FILE_SHARE_DELETE,
		nil,
		syscall.OPEN_EXISTING,
		syscall.FILE_ATTRIBUTE_NORMAL,
		0,
	)
	if err != nil {
		return err
	}
	defer syscall.CloseHandle(h)

	var cft, aft, wft syscall.Filetime
	var c, a, w *syscall.Filetime
	if ctime != nil {
		cft = syscall.NsecToFiletime(ctime.UTC().UnixNano())
		c = &cft
	}
	if atime != nil {
		aft = syscall.NsecToFiletime(atime.UTC().UnixNano())
		a = &aft
	}
	if mtime != nil {
		wft = syscall.NsecToFiletime(mtime.UTC().UnixNano())
		w = &wft
	}
	return syscall.SetFileTime(h, c, a, w)
}

func trySetAtimeMtime(path string, atime, mtime time.Time) bool {
	if err := trySetFileTimes(path, nil, &atime, &mtime); err != nil {
		return false
	}
	return timesMatch(path, &mtime, &atime, nil)
}

func trySetCtime(path string, ctime time.Time) bool {
	if err := trySetFileTimes(path, &ctime, nil, nil); err != nil {
		return false
	}
	return timesMatch(path, nil, nil, &ctime)
}
