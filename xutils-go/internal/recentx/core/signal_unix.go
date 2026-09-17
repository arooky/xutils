//go:build unix

package core

import (
	"os"
	"syscall"
)

// InterruptSignals Unix 监听 SIGINT / SIGTERM。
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
