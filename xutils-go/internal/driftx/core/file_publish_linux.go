package core

import "golang.org/x/sys/unix"

// 优先用内核的禁止覆盖重命名。部分挂载盘能创建硬链接，但不支持此标志。
func publishSnapshot(tmp, dest string) error {
	err := unix.Renameat2(unix.AT_FDCWD, tmp, unix.AT_FDCWD, dest, unix.RENAME_NOREPLACE)
	return finishSnapshotRename(tmp, dest, err)
}

func finishSnapshotRename(tmp, dest string, err error) error {
	switch err {
	case unix.ENOSYS, unix.EINVAL, unix.EOPNOTSUPP:
		return linkSnapshot(tmp, dest)
	default:
		// 包括已成功、目标被抢占和权限不足。此时都不能再发起另一次发布。
		return err
	}
}
