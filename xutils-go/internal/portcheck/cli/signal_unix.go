//go:build unix

package cli

import (
	"context"
	"io"
	"os"
	"os/signal"
	"syscall"

	"golang.org/x/sys/unix"
)

// armPipeSignals 只在批处理期间把 SIGPIPE 交给 Notify，使 stdout 断管变成 EPIPE 写错误。
// stop 恢复默认处置。不在 init 里改进程级行为，也不和 SIGINT/SIGTERM 共用通道。
func armPipeSignals() (stop func()) {
	ch := make(chan os.Signal, 1)
	signal.Notify(ch, syscall.SIGPIPE)
	return func() { signal.Stop(ch) }
}

// 继承的 stdin 可能是阻塞描述符，另一协程调用 Close 不能可靠唤醒 Read。
// 只在可读或挂断后读取，等待期间定期检查取消，不改描述符状态。
type batchInput struct {
	ctx  context.Context
	file *os.File
}

func batchFileReader(ctx context.Context, f *os.File) io.Reader {
	return batchInput{ctx: ctx, file: f}
}

func (in batchInput) Read(p []byte) (int, error) {
	raw, err := in.file.SyscallConn()
	if err != nil {
		return 0, err
	}
	var pollErr error
	err = raw.Control(func(fd uintptr) {
		poll := []unix.PollFd{{Fd: int32(fd), Events: unix.POLLIN}}
		for in.ctx.Err() == nil {
			n, e := unix.Poll(poll, 50)
			if e == unix.EINTR {
				continue
			}
			if e != nil || n > 0 {
				pollErr = e
				return
			}
		}
	})
	if err != nil {
		return 0, err
	}
	if pollErr != nil {
		return 0, pollErr
	}
	if err := in.ctx.Err(); err != nil {
		return 0, err
	}
	return in.file.Read(p)
}
