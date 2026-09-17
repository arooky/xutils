//go:build windows

package core

import "os"

// InterruptSignals Windows 仅监听 Ctrl+C。
func InterruptSignals() []os.Signal {
	return []os.Signal{os.Interrupt}
}

// ExitCodeForSignal Windows 中断统一 130。
func ExitCodeForSignal(sig os.Signal) int {
	_ = sig
	return ExitInterrupted
}
