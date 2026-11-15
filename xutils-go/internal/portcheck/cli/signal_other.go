//go:build !unix

package cli

// armPipeSignals 非 Unix 平台没有 SIGPIPE。写失败由 Write 的错误返回。
func armPipeSignals() (stop func()) {
	return func() {}
}
