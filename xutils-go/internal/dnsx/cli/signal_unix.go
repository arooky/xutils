//go:build unix

package cli

import (
	"os"
	"os/signal"
	"syscall"
)

// armPipeSignals 只在本次运行期间把 SIGPIPE 交给 Notify，使 stdout/stderr 断管变成 EPIPE。
// stop 恢复默认处置。不在 init 里改进程级行为，也不和 SIGINT/SIGTERM 共用通道。
func armPipeSignals() (stop func()) {
	ch := make(chan os.Signal, 1)
	signal.Notify(ch, syscall.SIGPIPE)
	return func() { signal.Stop(ch) }
}
