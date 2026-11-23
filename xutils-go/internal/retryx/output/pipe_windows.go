//go:build windows

package output

func reportPipeErrors() func() { return func() {} }
