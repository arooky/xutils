package core

import (
	"context"
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

func TestFileReplacementByFIFO(t *testing.T) {
	p := filepath.Join(t.TempDir(), "file")
	if err := os.WriteFile(p, []byte("x"), 0600); err != nil {
		t.Fatal(err)
	}
	r := inspectFile(context.Background(), p, "x", true, func(name string) (*os.File, error) {
		if err := os.Remove(name); err != nil {
			t.Fatal(err)
		}
		if err := syscall.Mkfifo(name, 0600); err != nil {
			t.Fatal(err)
		}
		return openForProbe(name)
	})
	if r.OK || r.Message != "not a regular file" {
		t.Fatalf("应拒绝已换成 FIFO 的文件 %+v", r)
	}
}
