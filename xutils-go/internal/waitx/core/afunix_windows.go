//go:build windows

package core

import "golang.org/x/sys/windows"

// AFUNIXSupported 探测 Windows 是否支持 AF_UNIX 流套接字。
// 创建套接字后立刻关掉，不绑定路径；失败则本机不支持，调用方应退出码 3。
func AFUNIXSupported() bool {
	s, err := windows.Socket(windows.AF_UNIX, windows.SOCK_STREAM, 0)
	if err != nil {
		return false
	}
	_ = windows.Closesocket(s)
	return true
}
