//go:build unix

package core

import (
	"os"
	"syscall"
)

// 即使普通文件刚被替换为命名管道，也不会等待写端接入。
func openForProbe(path string) (*os.File, error) {
	return os.OpenFile(path, os.O_RDONLY|syscall.O_NONBLOCK|syscall.O_NOCTTY, 0)
}
