// Package cliio 处理 CLI 自有结果流的首次写失败和参数诊断，不管理业务输出或子进程。
package cliio

import "io"

// ResultWriter 保存首次错误；短写也视为失败，后续写不再接触底层结果流。
// 调用方负责诊断与退出码，不能把它用于需要原文件句柄继承的子程序stdout。
type ResultWriter struct {
	Writer io.Writer
	err    error
}

func (w *ResultWriter) Write(p []byte) (int, error) {
	if w.err != nil {
		return 0, w.err
	}
	n, err := w.Writer.Write(p)
	if err == nil && n != len(p) {
		err = io.ErrShortWrite
	}
	if err != nil {
		w.err = err
	}
	return n, err
}
func (w *ResultWriter) Err() error { return w.err }
