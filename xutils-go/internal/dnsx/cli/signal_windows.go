//go:build windows

package cli

// armPipeSignals Windows 没有 SIGPIPE。写失败由 Write 的错误返回。
func armPipeSignals() (stop func()) {
	return func() {}
}
