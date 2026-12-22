//go:build !unix

package cli

import (
	"context"
	"io"
	"os"
)

// armPipeSignals 非 Unix 平台没有 SIGPIPE。写失败由 Write 的错误返回。
func armPipeSignals() (stop func()) {
	return func() {}
}

// Windows 的 os.File.Close 会取消管道上未完成的读取。
func batchFileReader(_ context.Context, f *os.File) io.Reader { return f }
