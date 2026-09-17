//go:build windows

package core

import (
	"io/fs"
	"os"
	"syscall"
)

// fileAttributeReparsePoint 是 Win32 FILE_ATTRIBUTE_REPARSE_POINT（0x400）。
// v0.1 凡带该属性的项一律跳过，不复制 sizex 的 ReparseTag 精判（设计文档 §2.3）。
const fileAttributeReparsePoint = 0x400

func isSkippedLink(info fs.FileInfo, path string) bool {
	_ = path
	if info.Mode()&os.ModeSymlink != 0 {
		return true
	}
	if d, ok := info.Sys().(*syscall.Win32FileAttributeData); ok {
		return d.FileAttributes&fileAttributeReparsePoint != 0
	}
	return false
}
