//go:build unix

package core

// AFUNIXSupported Linux / macOS 始终支持 AF_UNIX（设计文档 §2.3 unix）。
func AFUNIXSupported() bool {
	return true
}
