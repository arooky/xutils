//go:build !windows

package core

import (
	"fmt"
	"syscall"
)

// deviceID 返回路径所在文件系统的设备标识（st_dev），用于 -x/--one-file-system
// 跨设备边界检测（文档 §5.8）。Unix 下直接取 syscall.Stat_t.Dev。
func deviceID(path string) (string, error) {
	var st syscall.Stat_t
	if err := syscall.Stat(path, &st); err != nil {
		return "", err
	}
	return fmt.Sprintf("%d", st.Dev), nil
}
