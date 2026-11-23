//go:build unix

package cli

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareRetryxSignalConsole() error { return nil }

func configureRetryxSignalProcess(_ *exec.Cmd) {}

func retryxRuntimeSignals() []string { return []string{"interrupt", "terminate"} }

func sendRetryxSignal(process *os.Process, name string) (int, error) {
	if name == "terminate" {
		return 143, process.Signal(syscall.SIGTERM)
	}
	return 130, process.Signal(os.Interrupt)
}
