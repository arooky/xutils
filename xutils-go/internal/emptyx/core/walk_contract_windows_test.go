//go:build windows

package core

import "testing"

func TestScanFifoNotEmptyFile(t *testing.T) {
	t.Skip("Windows 临时目录无法稳定创建 fifo/socket；非普通文件不报空只在 Unix 实跑")
}
