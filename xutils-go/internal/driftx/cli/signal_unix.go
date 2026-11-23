//go:build unix

package cli

import (
	"os"
	"syscall"
)

func interruptSignals() []os.Signal { return []os.Signal{os.Interrupt, syscall.SIGTERM} }
func exitForSignal(s os.Signal) int {
	if s == syscall.SIGTERM {
		return 143
	}
	return 130
}
