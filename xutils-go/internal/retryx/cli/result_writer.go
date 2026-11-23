package cli

import "io"

// 只记录本工具结果写入；外部命令继续继承原stdout，避免引入额外管道和Wait语义。
type resultWriter struct {
	io.Writer
	err      error
	reported bool
}

func (w *resultWriter) Write(data []byte) (int, error) {
	if w.err != nil {
		return 0, w.err
	}
	n, err := w.Writer.Write(data)
	if err == nil && n != len(data) {
		err = io.ErrShortWrite
	}
	if err != nil {
		w.err = err
	}
	return n, err
}

func markOutputError(w io.Writer) {
	if tracked, ok := w.(*resultWriter); ok {
		tracked.reported = true
	}
}
