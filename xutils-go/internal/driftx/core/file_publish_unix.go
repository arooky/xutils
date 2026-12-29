//go:build unix && !linux

package core

// 其他 Unix 在目标为空时才可创建硬链接。
func publishSnapshot(tmp, dest string) error {
	return linkSnapshot(tmp, dest)
}
