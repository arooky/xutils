//go:build windows

package core

import "testing"

// TestDeviceID_Windows 验证 W10：deviceID 对临时目录返回非空卷序列号且无错误。
// deviceID 是 -x/--one-file-system 跨设备边界检测的基础设施（文档 §5.8）。
func TestDeviceID_Windows(t *testing.T) {
	dir := t.TempDir()
	id, err := deviceID(dir)
	if err != nil {
		t.Fatalf("deviceID(%s) 返回错误：%v", dir, err)
	}
	if id == "" {
		t.Errorf("deviceID(%s) 应返回非空设备标识（卷序列号）", dir)
	}
}
