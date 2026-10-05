//go:build windows

package core

import "golang.org/x/sys/windows"

// replaceSnapshotFile 用 MoveFileExW 在同目录替换目标。
// 失败时调用方删除临时文件；此处不得删除 dest 再重试。
func replaceSnapshotFile(tmp, dest string) error {
	from, err := windows.UTF16PtrFromString(tmp)
	if err != nil {
		return err
	}
	to, err := windows.UTF16PtrFromString(dest)
	if err != nil {
		return err
	}
	return windows.MoveFileEx(from, to, windows.MOVEFILE_REPLACE_EXISTING|windows.MOVEFILE_WRITE_THROUGH)
}
