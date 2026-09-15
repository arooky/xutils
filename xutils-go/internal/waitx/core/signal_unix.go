//go:build unix

package core

import (
	"os"
	"syscall"
)

// InterruptSignals 是 waitx 自身监听的信号。
func InterruptSignals() []os.Signal {
	return []os.Signal{os.Interrupt, syscall.SIGTERM}
}

// ExitCodeForSignal 对齐 shell 惯例：SIGINT=130，SIGTERM=143。
func ExitCodeForSignal(sig os.Signal) int {
	if sig == syscall.SIGTERM {
		return ExitSigTerm
	}
	return ExitInterrupted
}
