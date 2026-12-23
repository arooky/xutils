package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func TestDirectoryReplacedWithFIFO(t *testing.T) {
	root := t.TempDir()
	child := filepath.Join(root, "changed")
	mustMkdir(t, child)
	open := func(path string) (directoryReader, error) {
		if path == child {
			if err := os.Remove(path); err != nil {
				return nil, err
			}
			if err := syscall.Mkfifo(path, 0o600); err != nil {
				return nil, err
			}
		}
		return openDirectory(path)
	}
	done := make(chan struct{})
	go func() {
		defer close(done)
		rep, failure := statPath(t.Context(), root, WalkOptions{}, open)
		if failure != nil || rep.Dirs != 2 || len(rep.Errors) != 1 || rep.Errors[0].Path != child || rep.Errors[0].Code != CodeIOError {
			t.Errorf("目录替换为 FIFO：%+v / %v", rep, failure)
		}
	}()
	select {
	case <-done:
	case <-time.After(2 * time.Second):
		// 回归时唤醒阻塞在读端的打开操作。
		if f, err := os.OpenFile(child, os.O_WRONLY|syscall.O_NONBLOCK, 0); err == nil {
			_ = f.Close()
		}
		t.Fatal("目录替换为命名管道后等待了写端")
	}
}
