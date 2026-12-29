//go:build unix

package core

import (
	"errors"
	"golang.org/x/sys/unix"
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
