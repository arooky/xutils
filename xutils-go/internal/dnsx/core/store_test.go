package core

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestStoreBoundedSpillReplayAndCleanup(t *testing.T) {
	root := t.TempDir()
	s := newRecordStore(context.Background(), 1024, root)
	for i := 0; i < 2000; i++ {
		if e := s.append([]byte("合成记录"), 1); e != nil {
			t.Fatal(e)
		}
		if s.used > s.limit {
			t.Fatal("小块预算超界")
		}
	}
	if s.file == nil || s.memory != nil {
		t.Fatal("历史未释放到单一文件")
	}
	count := 0
	if e := s.each(func(raw []byte, n int) error {
		if !bytes.Equal(raw, []byte("合成记录")) || n != 1 {
			t.Fatal("记录变化")
		}
		count++
		return nil
	}); e != nil || count != 2000 {
		t.Fatalf("%d %v", count, e)
	}
	if e := s.close(); e != nil {
		t.Fatal(e)
	}
	entries, _ := os.ReadDir(root)
	if len(entries) != 0 {
		t.Fatal("遗留私有文件")
	}
}

func TestStoreCompressedCopiesAndCorruption(t *testing.T) {
	s := newRecordStore(context.Background(), 1, t.TempDir())
	defer s.close()
	if e := s.append([]byte(`{"records":[]}`), 1000000); e != nil {
		t.Fatal(e)
	}
	if s.physical != 1 || s.count != 1000000 {
		t.Fatal("未压缩重复计数")
	}
	if e := s.buffer.Flush(); e != nil {
		t.Fatal(e)
	}
	fi, _ := s.file.Stat()
	if fi.Size() > 128 {
		t.Fatal("压缩段磁盘大小随次数增长")
	}
	if _, e := s.file.WriteAt([]byte{0xff}, 8); e != nil {
		t.Fatal(e)
	}
	called := false
	if e := s.each(func([]byte, int) error { called = true; return nil }); e == nil || called {
		t.Fatal("损坏的长度头未在分配前拒绝")
	}
}

type storeFailureWriter struct{ short bool }

func (w storeFailureWriter) Write(p []byte) (int, error) {
	if w.short {
		return len(p) / 2, nil
	}
	return 0, errors.New("合成磁盘满")
}
func TestStoreWriteFailureDoesNotAdvanceAndCleans(t *testing.T) {
	for _, short := range []bool{false, true} {
		root := t.TempDir()
		s := newRecordStore(context.Background(), 1, root)
		if e := s.append([]byte("first"), 1); e != nil {
			t.Fatal(e)
		}
		s.writer = storeFailureWriter{short}
		if e := s.append([]byte("second"), 1); e == nil {
			t.Fatal("忽略暂存短写/错误")
		}
		if s.count != 1 {
			t.Fatal("失败记录计数前进")
		}
		if e := s.close(); e != nil {
			t.Fatal(e)
		}
		entries, _ := os.ReadDir(root)
		if len(entries) != 0 {
			t.Fatal("失败遗留暂存")
		}
	}
}

func TestStoreCreateFailureAndCancelledReplay(t *testing.T) {
	p := filepath.Join(t.TempDir(), "not-directory")
	_ = os.WriteFile(p, []byte("marker"), 0600)
	s := newRecordStore(context.Background(), 1, p)
	if e := s.append([]byte("data"), 1); e == nil {
		t.Fatal("坏临时根未失败")
	}
	ctx, cancel := context.WithCancel(context.Background())
	s = newRecordStore(ctx, 1024, t.TempDir())
	defer s.close()
	_ = s.append([]byte("data"), 1000000)
	cancel()
	if e := s.each(func([]byte, int) error { return nil }); !errors.Is(e, context.Canceled) {
		t.Fatal(e)
	}
}

func TestNameStoreValidatesAllBeforeReplayAndPreservesDuplicates(t *testing.T) {
	root := t.TempDir()
	t.Setenv("TMPDIR", root)
	t.Setenv("TEMP", root)
	var input bytes.Buffer
	for i := 0; i < 10000; i++ {
		input.WriteString("dnsx-stub.test\n")
	}
	n, e := ReadNameStore(context.Background(), &input)
	if e != nil {
		t.Fatal(e)
	}
	if n.s.memory != nil || n.s.file == nil {
		t.Fatal("长清单仍全部在内存")
	}
	count := 0
	if err := n.Each(func(name string) error {
		if name != "dnsx-stub.test" {
			t.Fatal(name)
		}
		count++
		return nil
	}); err != nil || count != 10000 {
		t.Fatalf("%d %v", count, err)
	}
	if err := n.Close(); err != nil {
		t.Fatal(err)
	}
	input.WriteString("valid.test\nbad name\n")
	if n, e = ReadNameStore(context.Background(), &input); n != nil || e == nil {
		t.Fatal("坏尾行保留了有效前缀")
	}
	entries, _ := os.ReadDir(root)
	if len(entries) != 0 {
		t.Fatal("预检失败遗留文件")
	}
}

func TestNameStoreCancellationUnblocksOwnedPipe(t *testing.T) {
	r, w, e := os.Pipe()
	if e != nil {
		t.Fatal(e)
	}
	defer r.Close()
	defer w.Close()
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan *Error, 1)
	go func() { _, e := ReadNameStore(ctx, r); done <- e }()
	cancel()
	select {
	case e := <-done:
		if e == nil {
			t.Fatal("取消无错误")
		}
	case <-time.After(time.Second):
		t.Fatal("输入取消仍阻塞")
	}
}

var _ io.Writer = storeFailureWriter{}

func TestStoreCloseFailureStillRemovesOwnedFiles(t *testing.T) {
	root := t.TempDir()
	s := newRecordStore(context.Background(), 1, root)
	if e := s.append([]byte("record"), 1); e != nil {
		t.Fatal(e)
	}
	if e := s.file.Close(); e != nil {
		t.Fatal(e)
	}
	if e := s.close(); !errors.Is(e, os.ErrClosed) {
		t.Fatalf("关闭错误被丢弃：%v", e)
	}
	entries, _ := os.ReadDir(root)
	if len(entries) != 0 {
		t.Fatal("关闭失败阻止后续清理尝试")
	}
}
