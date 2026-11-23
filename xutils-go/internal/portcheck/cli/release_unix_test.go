//go:build unix

package cli

import (
	"syscall"
	"testing"
)

func TestReleaseUnixSignals(t *testing.T) {
	bin := buildPortcheck(t)
	for _, c := range []struct {
		signal syscall.Signal
		exit   int
	}{{syscall.SIGINT, 130}, {syscall.SIGTERM, 143}} {
		t.Run(c.signal.String(), func(t *testing.T) {
			releaseSignalScenario(t, bin, c.exit, func(pid int) error { return syscall.Kill(pid, c.signal) })
		})
	}
}
