package core

import (
	"os"
	"testing"

	"golang.org/x/sys/windows"
)

func TestUDPWindowsPortReset(t *testing.T) {
	err := os.NewSyscallError("WSARecv", windows.WSAECONNRESET)
	if failureStatus(err, stageUDPRead) != StatusRefused || failureStatus(err, stageDial) != StatusUnreachable {
		t.Fatal("仅 UDP 发包后的读重置可以解释为端口拒绝")
	}
}
