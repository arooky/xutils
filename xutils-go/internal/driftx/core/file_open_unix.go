//go:build unix

package core

import (
	"errors"
	"golang.org/x/sys/unix"
	"io/fs"
	"os"
)

func openNonblockingFile(path string, flags int) (*os.File, error) {
	f, err := os.OpenFile(path, flags|unix.O_NONBLOCK, 0)
	// 没有读端的FIFO以只写方式非阻塞打开返回ENXIO，不等待另一个进程。
	if errors.Is(err, unix.ENXIO) {
		return nil, errNotRegularFile
	}
	return f, err
}

func createSnapshotFile(name string, mode fs.FileMode, _ bool, _ string) (*os.File, error) {
	return os.OpenFile(name, os.O_WRONLY|os.O_CREATE|os.O_EXCL, mode)
}
