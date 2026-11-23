//go:build unix

package output

import (
	"os"
	"os/signal"
	"syscall"
)

// 仅发布结果时让标准输出断管返回EPIPE；此时目标进程已结束。
func reportPipeErrors() func() {
	previouslyIgnored := signal.Ignored(syscall.SIGPIPE)
	channel := make(chan os.Signal, 1)
	signal.Notify(channel, syscall.SIGPIPE)
	return func() {
		signal.Stop(channel)
		if previouslyIgnored {
			signal.Ignore(syscall.SIGPIPE)
		}
	}
}
