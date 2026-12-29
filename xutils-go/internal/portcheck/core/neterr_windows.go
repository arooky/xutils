package core

import (
	"errors"

	"golang.org/x/sys/windows"
)

const (
	nativeRefused = windows.WSAECONNREFUSED
	nativeTimeout = windows.WSAETIMEDOUT
)

// Winsock 在已连接 UDP 套接字上用 WSAECONNRESET 报告端口不可达。
func udpPortReset(err error) bool { return errors.Is(err, windows.WSAECONNRESET) }
