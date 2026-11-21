//go:build unix

package cli

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareWaitxSignalConsole() error { return nil }

func configureWaitxSignalProcess(_ *exec.Cmd) {}

func waitxRuntimeSignals() []string { return []string{"interrupt", "terminate"} }

func sendWaitxSignal(process *os.Process, name string) (int, error) {
	if name == "terminate" {
		return 143, process.Signal(syscall.SIGTERM)
	}
	return 130, process.Signal(os.Interrupt)
}
