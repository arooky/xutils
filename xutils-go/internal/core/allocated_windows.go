//go:build windows

package core

import (
	"io/fs"
	"os"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modkernel32                = syscall.NewLazyDLL("kernel32.dll")
	procGetCompressedFileSizeW = modkernel32.NewProc("GetCompressedFileSizeW")
)

const invalidFileSize = ^uint32(0) // 0xFFFFFFFF，GetCompressedFileSizeW 失败哨兵

// fileStandardInfo 对应 Win32 FILE_STANDARD_INFO（x/sys v0.48 未导出该结构体）。
type fileStandardInfo struct {
	AllocationSize int64
	EndOfFile      int64
	NumberOfLinks  uint32
	DeletePending  byte
	Directory      byte
	_              [2]byte
}

// allocatedSize 返回 path 的磁盘占用（文档 §5.2）：
// 先 GetCompressedFileSizeW（NTFS 压缩/稀疏的“磁盘上大小”），
// 失败则 FILE_STANDARD_INFO.AllocationSize，再失败回退 apparent。
func allocatedSize(path string, info fs.FileInfo) int64 {
	if n, ok := compressedFileSize(path); ok {
		return n
	}
	if n, ok := fileAllocationSize(path); ok {
		return n
	}
	return info.Size()
}

func compressedFileSize(path string) (int64, bool) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return 0, false
	}
	var high uint32
	r0, _, e1 := procGetCompressedFileSizeW.Call(uintptr(unsafe.Pointer(p)), uintptr(unsafe.Pointer(&high)))
	low := uint32(r0)
	if low == invalidFileSize && e1 != syscall.Errno(0) {
		return 0, false
	}
	return int64(high)<<32 | int64(low), true
}

func fileAllocationSize(path string) (int64, bool) {
	f, err := os.Open(path)
	if err != nil {
		return 0, false
	}
	defer func() { _ = f.Close() }()

	return allocationByHandle(windows.Handle(f.Fd()))
}

// 查询未跟随的链接时，也不能通过占用查询打开它的目标。
func linkAllocatedSize(path string, info fs.FileInfo) int64 {
	p, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return info.Size()
	}
	h, err := windows.CreateFile(p, windows.FILE_READ_ATTRIBUTES,
		windows.FILE_SHARE_READ|windows.FILE_SHARE_WRITE|windows.FILE_SHARE_DELETE, nil,
		windows.OPEN_EXISTING, windows.FILE_FLAG_OPEN_REPARSE_POINT|windows.FILE_FLAG_BACKUP_SEMANTICS, 0)
	if err != nil {
		return info.Size()
	}
	defer windows.CloseHandle(h)
	if n, ok := allocationByHandle(h); ok {
		return n
	}
	return info.Size()
}

func allocationByHandle(h windows.Handle) (int64, bool) {
	var info fileStandardInfo
	err := windows.GetFileInformationByHandleEx(
		h,
		windows.FileStandardInfo,
		(*byte)(unsafe.Pointer(&info)),
		uint32(unsafe.Sizeof(info)),
	)
	if err != nil || info.AllocationSize < 0 {
		return 0, false
	}
	return info.AllocationSize, true
}
