//go:build windows

package core

import "golang.org/x/sys/windows"

// publishSnapshot 用 MoveFileExW 发布同目录快照，不设置覆盖标志。
// 失败时调用方删除临时文件；此处不得删除 dest 再重试。
func publishSnapshot(tmp, dest string) error {
	from, err := windows.UTF16PtrFromString(tmp)
	if err != nil {
		return err
	}
	to, err := windows.UTF16PtrFromString(dest)
	if err != nil {
		return err
	}
	return windows.MoveFileEx(from, to, windows.MOVEFILE_WRITE_THROUGH)
}
