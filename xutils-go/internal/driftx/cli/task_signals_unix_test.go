//go:build unix

package cli

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareDriftxSignalConsole() error { return nil }

func configureDriftxSignalProcess(_ *exec.Cmd) {}

func driftxRuntimeSignals() []string { return []string{"interrupt", "terminate"} }

func sendDriftxSignal(process *os.Process, name string) (int, error) {
	if name == "terminate" {
		return 143, process.Signal(syscall.SIGTERM)
	}
	return 130, process.Signal(os.Interrupt)
}
