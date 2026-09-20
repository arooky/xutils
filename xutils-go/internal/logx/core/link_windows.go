//go:build windows

package core

import (
	"io/fs"
	"os"
	"syscall"
)

const fileAttributeReparsePoint = 0x400

// isSkippedLink 递归时跳过符号链接与 junction（ReparsePoint），不跟随目录链接。
func isSkippedLink(info fs.FileInfo) bool {
	if info.Mode()&os.ModeSymlink != 0 {
		return true
	}
	if d, ok := info.Sys().(*syscall.Win32FileAttributeData); ok {
		return d.FileAttributes&fileAttributeReparsePoint != 0
	}
	return false
}
