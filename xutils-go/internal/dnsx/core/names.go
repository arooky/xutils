package core

import (
	"context"
	"fmt"
	"io"
)

type NameStore struct{ s *recordStore }

func ReadNameStore(ctx context.Context, r io.Reader) (*NameStore, *Error) {
	s := newRecordStore(ctx, storeMemoryBytes, "")
	// 解析者只持有一条当前行，存储由本协程拥有；取消后不再有写私有文件的协程。
	names := make(chan string)
	done := make(chan *Error, 1)
	readerCtx, cancel := context.WithCancel(s.ctx)
	defer cancel()
	go func() {
		done <- ReadNamesTo(r, func(name string) error {
			select {
			case names <- name:
				return nil
			case <-readerCtx.Done():
				return readerCtx.Err()
			}
		})
	}()
	finish := func(e *Error) (*NameStore, *Error) {
		if cleanup := s.close(); cleanup != nil {
			return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("无法清理输入暂存（原错误：%s）：%v", e.Message, cleanup)}
		}
		return nil, e
	}
	abortReader := func() {
		cancel()
		if closer, ok := r.(io.Closer); ok {
			_ = closer.Close()
		}
	}
	for {
		select {
		case <-s.ctx.Done():
			abortReader()
			return finish(&Error{Code: CodeIOError, Message: s.ctx.Err().Error()})
		case name := <-names:
			if err := s.append([]byte(name), 1); err != nil {
				abortReader()
				return finish(&Error{Code: CodeIOError, Message: "无法保存stdin清单：" + err.Error()})
			}
		case e := <-done:
			if e != nil {
				return finish(e)
			}
			if err := s.each(func([]byte, int) error { return nil }); err != nil {
				return finish(&Error{Code: CodeIOError, Message: "无法校验stdin清单：" + err.Error()})
			}
			return &NameStore{s}, nil
		}
	}
}
func (n *NameStore) Each(fn func(string) error) error {
	return n.s.each(func(raw []byte, copies int) error {
		for i := 0; i < copies; i++ {
			if err := fn(string(raw)); err != nil {
				return err
			}
		}
		return nil
	})
}
func (n *NameStore) Close() error { return n.s.close() }
