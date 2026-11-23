//go:build windows

package cli

import "os"

func interruptSignals() []os.Signal { return []os.Signal{os.Interrupt} }
func exitForSignal(os.Signal) int   { return 130 }
