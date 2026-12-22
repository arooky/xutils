//go:build unix

package cli

import (
	"fmt"
	"os"
	"syscall"

	"github.com/xutils/xutils-go/internal/exitx/core"
	"golang.org/x/sys/unix"
)

func childSignal(state *os.ProcessState) *core.TerminationSignal {
	status, ok := state.Sys().(syscall.WaitStatus)
	if !ok || !status.Signaled() {
		return nil
	}
	sig := status.Signal()
	name := unix.SignalName(sig)
	if name == "" {
		// 实时信号等可能不在当前平台的名称表中。
		name = fmt.Sprintf("signal_%d", sig)
	}
	return &core.TerminationSignal{Number: int(sig), Name: name}
}
