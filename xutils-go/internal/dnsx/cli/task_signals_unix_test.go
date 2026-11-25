//go:build unix

package cli

import (
	"os"
	"os/exec"
	"syscall"
)

func prepareDnsxSignalConsole() error { return nil }

func configureDnsxSignalProcess(_ *exec.Cmd) {}

func dnsxRuntimeSignals() []string { return []string{"interrupt", "terminate"} }

func sendDnsxSignal(process *os.Process, name string) (int, error) {
	if name == "terminate" {
		return 143, process.Signal(syscall.SIGTERM)
	}
	return 130, process.Signal(os.Interrupt)
}
