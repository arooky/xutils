//go:build !windows

package core

import "os"

// replaceSnapshotFile 用同目录 rename 替换目标。
// 失败时调用方删除临时文件；此处不得删除 dest 再重试。
func replaceSnapshotFile(tmp, dest string) error {
	return os.Rename(tmp, dest)
}
