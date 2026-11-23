//go:build windows

package core

import (
	"golang.org/x/sys/windows"
	"io/fs"
	"os"
	"runtime"
	"unsafe"
)

func openNonblockingFile(path string, flags int) (*os.File, error) {
	return os.OpenFile(path, flags, 0)
}

// 在创建时保护DACL，消除空文件先宽松创建后再收紧的可窃读句柄窗口。
// 新快照保持既有默认继承策略，只有覆盖已有文件才复制目标DACL。
var readSnapshotSecurity = windows.GetNamedSecurityInfo

func createSnapshotFile(name string, mode fs.FileMode, existing bool, dest string) (*os.File, error) {
	if !existing {
		return os.OpenFile(name, os.O_WRONLY|os.O_CREATE|os.O_EXCL, mode)
	}
	sd, err := readSnapshotSecurity(dest, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
	if err != nil {
		return nil, err
	}
	if err = sd.SetControl(windows.SE_DACL_PROTECTED, windows.SE_DACL_PROTECTED); err != nil {
		return nil, err
	}
	attrs := windows.SecurityAttributes{Length: uint32(unsafe.Sizeof(windows.SecurityAttributes{})), SecurityDescriptor: sd}
	p, err := windows.UTF16PtrFromString(name)
	if err != nil {
		return nil, err
	}
	h, err := windows.CreateFile(p, windows.GENERIC_WRITE, windows.FILE_SHARE_READ|windows.FILE_SHARE_WRITE|windows.FILE_SHARE_DELETE, &attrs, windows.CREATE_NEW, windows.FILE_ATTRIBUTE_NORMAL, 0)
	runtime.KeepAlive(sd)
	if err != nil {
		return nil, &os.PathError{Op: "创建受保护暂存", Path: name, Err: err}
	}
	return os.NewFile(uintptr(h), name), nil
}
