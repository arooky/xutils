package cliio_test

import (
	"errors"
	"github.com/xutils/xutils-go/internal/cliio"
	"io"
	"testing"
)

type failWriter struct {
	calls int
	err   error
	short bool
}

func (w *failWriter) Write(p []byte) (int, error) {
	w.calls++
	if w.short {
		return len(p) - 1, nil
	}
	return 0, w.err
}
func TestResultWriterPreservesFirstFailure(t *testing.T) {
	for _, short := range []bool{false, true} {
		cause := errors.New("合成断管")
		dst := &failWriter{err: cause, short: short}
		w := &cliio.ResultWriter{Writer: dst}
		_, err := io.WriteString(w, "result")
		want := cause
		if short {
			want = io.ErrShortWrite
		}
		if !errors.Is(err, want) || !errors.Is(w.Err(), want) {
			t.Fatalf("首错丢失：%v/%v", err, w.Err())
		}
		_, err = w.Write([]byte("second"))
		if dst.calls != 1 || !errors.Is(err, want) {
			t.Fatal("写失败后再次发布结果")
		}
	}
}
