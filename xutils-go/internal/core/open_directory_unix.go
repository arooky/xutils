//go:build unix

package core

import (
	"os"
	"syscall"
)

// 与 os.ReadDir 一样要求打开的对象是目录。若遍历前被替换为 FIFO，不能等待写端。
func openDirectory(path string) (directoryReader, error) {
	return os.OpenFile(path, os.O_RDONLY|syscall.O_DIRECTORY, 0)
}
