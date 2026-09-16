//go:build windows

package core

import (
	"fmt"
	"os"
	"syscall"
)

// deviceID 返回路径所在文件系统的设备标识（VolumeSerialNumber），用于 -x/--one-file-system
// 跨设备边界检测（文档 §5.8）。Windows 下复用 GetFileInformationByHandle 取卷序列号。
func deviceID(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer func() { _ = f.Close() }()

	var by syscall.ByHandleFileInformation
	if err := syscall.GetFileInformationByHandle(syscall.Handle(f.Fd()), &by); err != nil {
		return "", err
	}
	return fmt.Sprintf("%d", by.VolumeSerialNumber), nil
}
