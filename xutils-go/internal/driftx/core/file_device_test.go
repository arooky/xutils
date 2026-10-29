package core

import (
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"testing"
	"time"
)

// modeInfo 是测试注入的文件元数据。普通用户创建不了字符设备，用它覆盖 stat。
type modeInfo struct {
	name string
	mode fs.FileMode
}

func (m modeInfo) Name() string       { return m.name }
func (m modeInfo) Size() int64        { return 0 }
func (m modeInfo) Mode() fs.FileMode  { return m.mode }
func (m modeInfo) ModTime() time.Time { return time.Time{} }
func (m modeInfo) IsDir() bool        { return m.mode.IsDir() }
func (m modeInfo) Sys() any           { return nil }

const nonRegularLimit = 2 * time.Second

func mustFinish(t *testing.T, fn func()) {
	t.Helper()
	done := make(chan struct{})
	go func() {
		defer close(done)
		fn()
	}()
	select {
	case <-done:
	case <-time.After(nonRegularLimit):
		t.Fatalf("超过 %s 仍未返回，疑似阻塞在非普通文件上", nonRegularLimit)
	}
}

func assertNotRegular(t *testing.T, e *Error) {
	t.Helper()
	if e == nil || e.Code != CodeNotAFile || ExitCodeFor(e) != ExitInvalidInput {
		t.Fatalf("want not_a_file 3，got %#v", e)
	}
}

func withPathMeta(t *testing.T, path string, mode fs.FileMode) {
	t.Helper()
	prevStat, prevLstat := statPath, lstatPath
	info := modeInfo{name: filepath.Base(path), mode: mode}
	statPath = func(p string) (os.FileInfo, error) {
		if p == path {
			return info, nil
		}
		return prevStat(p)
	}
	lstatPath = func(p string) (os.FileInfo, error) {
		if p == path {
			return info, nil
		}
		return prevLstat(p)
	}
	t.Cleanup(func() {
		statPath = prevStat
		lstatPath = prevLstat
	})
}

func TestCharDeviceMetadataRejected(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "chardev")
	withPathMeta(t, path, os.ModeCharDevice|0o644)

	var readErr *Error
	mustFinish(t, func() { _, readErr = ReadDocument(path) })
	assertNotRegular(t, readErr)
	var writeErr *Error
	mustFinish(t, func() { writeErr = WriteDocument(path, Capture(testProbe())) })
	assertNotRegular(t, writeErr)
	var toolErr *Error
	mustFinish(t, func() { _, toolErr = ReadToolsFile(path) })
	assertNotRegular(t, toolErr)
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(path, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errNotRegularFile) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	if _, err := os.Lstat(path); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("注入的字符设备路径不应被创建：%v", err)
	}
	assertNoDriftxTemp(t, dir)
}
