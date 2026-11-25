package cli

import (
	"context"
	"github.com/xutils/xutils-go/internal/cliio"
	"io"
	"os"
	"sync/atomic"
)

type resultOutput struct {
	*cliio.ResultWriter
	diagnosed bool
	cancelled atomic.Bool
}

func markOutputError(w io.Writer) {
	if output, ok := w.(*resultOutput); ok {
		output.diagnosed = true
	}
}

type fileWriteRequest struct {
	data []byte
	done chan fileWriteResult
}
type fileWriteResult struct {
	n   int
	err error
}
type cancellableFileWriter struct {
	ctx        context.Context
	file       *os.File
	requests   chan fileWriteRequest
	stop, done chan struct{}
	buffer     []byte
	state      *resultOutput
}

const fileWriteChunk = 256 << 10

// 每次只允许一个私有块进入系统写。取消后不再等待不可取消的继承管道，主流程
// 清理暂存并返回给薄main，由os.Exit结束本CLI进程内至多一个阻塞写协程。
// 不改变父shell共享的文件状态标志，不把该适配器承诺为长期驻留SDK。
func (w *cancellableFileWriter) Write(data []byte) (int, error) {
	total := 0
	for len(data) > 0 {
		if err := w.ctx.Err(); err != nil {
			w.state.cancelled.Store(true)
			return total, err
		}
		size := min(len(data), fileWriteChunk)
		if cap(w.buffer) < size {
			w.buffer = make([]byte, size)
		}
		owned := w.buffer[:size]
		copy(owned, data[:size])
		request := fileWriteRequest{owned, make(chan fileWriteResult, 1)}
		select {
		case w.requests <- request:
		case <-w.ctx.Done():
			w.state.cancelled.Store(true)
			return total, w.ctx.Err()
		}
		select {
		case result := <-request.done:
			total += result.n
			if result.err != nil {
				return total, result.err
			}
			if result.n != size {
				return total, io.ErrShortWrite
			}
			data = data[size:]
		case <-w.ctx.Done():
			w.state.cancelled.Store(true)
			return total, w.ctx.Err()
		}
	}
	return total, nil
}

func armOutputCancellation(ctx context.Context, w io.Writer) func() {
	state, ok := w.(*resultOutput)
	if !ok {
		return func() {}
	}
	file, ok := state.Writer.(*os.File)
	if !ok {
		return func() {
			if ctx.Err() != nil {
				state.cancelled.Store(true)
			}
		}
	}
	writer := &cancellableFileWriter{ctx: ctx, file: file, requests: make(chan fileWriteRequest), stop: make(chan struct{}), done: make(chan struct{}), state: state}
	state.Writer = writer
	go func() {
		defer close(writer.done)
		for {
			select {
			case request := <-writer.requests:
				n, e := file.Write(request.data)
				request.done <- fileWriteResult{n, e}
			case <-writer.stop:
				return
			case <-ctx.Done():
				return
			}
		}
	}()
	return func() {
		if ctx.Err() != nil {
			state.cancelled.Store(true)
		}
		close(writer.stop)
		if ctx.Err() == nil {
			<-writer.done
		}
	}
}
func outputCancelled(w io.Writer) bool {
	state, ok := w.(*resultOutput)
	return ok && state.cancelled.Load()
}

type diagnosticWriter struct {
	*lockedWriter
	worker *cancellableFileWriter
}

func (d *diagnosticWriter) tryCancelDiagnostic(data []byte) {
	request := fileWriteRequest{append([]byte(nil), data...), make(chan fileWriteResult, 1)}
	select {
	case d.worker.requests <- request:
	default:
	}
}
func armDiagnosticCancellation(ctx context.Context, w io.Writer) (io.Writer, func()) {
	if _, ok := w.(*os.File); !ok {
		return w, func() {}
	}
	state := &resultOutput{ResultWriter: &cliio.ResultWriter{Writer: w}}
	stop := armOutputCancellation(ctx, state)
	return &diagnosticWriter{&lockedWriter{w: state}, state.Writer.(*cancellableFileWriter)}, stop
}
