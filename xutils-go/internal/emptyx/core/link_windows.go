//go:build windows

package core

import (
	"fmt"
	"io/fs"
	"os"
	"syscall"
)

// Windows 的 os.OpenFile 无需额外的目录标志。
const directoryFlag = 0

// dirKey 是目录目标的唯一标识，供 --follow 祖先链判环。
type dirKey string

// fileAttributeReparsePoint 是 Win32 FILE_ATTRIBUTE_REPARSE_POINT（0x400）。
// 缺省凡带该属性的项一律跳过，不复制 sizex 的 ReparseTag 精判（设计文档 §2.2）。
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

// dirID 返回目录的唯一标识（卷序列号 + 文件索引）。os.Open 跟随 junction，用于祖先链判环。
func dirID(path string) (dirKey, bool) {
	f, err := os.Open(path)
	if err != nil {
		return "", false
	}
	defer func() { _ = f.Close() }()

	var by syscall.ByHandleFileInformation
	if err := syscall.GetFileInformationByHandle(syscall.Handle(f.Fd()), &by); err != nil {
		return "", false
	}
	return dirKey(fmt.Sprintf("%d:%d:%d", by.VolumeSerialNumber, by.FileIndexHigh, by.FileIndexLow)), true
}
