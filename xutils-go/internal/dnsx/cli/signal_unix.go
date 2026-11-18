//go:build unix

package cli

import (
	"os"
	"os/signal"
	"syscall"
)

// 已忽略 SIGPIPE 时无需 Notify；否则 Stop 不会保留 signal.Ignore 的状态。
func armPipeSignals() (stop func()) {
	if signal.Ignored(syscall.SIGPIPE) {
		return func() {}
	}
	ch := make(chan os.Signal, 1)
	signal.Notify(ch, syscall.SIGPIPE)
	return func() { signal.Stop(ch) }
}
