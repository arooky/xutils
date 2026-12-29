//go:build unix

package core

import (
	"errors"
	"net"
	"os"
	"path/filepath"
	"syscall"
	"testing"
)

func TestSnapshotConflictPreservesPermissions(t *testing.T) {
	for _, mode := range []os.FileMode{0600, 0644} {
		t.Run(mode.String(), func(t *testing.T) {
			dir := t.TempDir()
			p := filepath.Join(dir, "snapshot")
			if err := os.WriteFile(p, []byte("old"), mode); err != nil {
				t.Fatal(err)
			}
			if err := os.Chmod(p, mode); err != nil {
				t.Fatal(err)
			}
			link := filepath.Join(dir, "link")
			symlinkOrSkip(t, "snapshot", link)
			for _, name := range []string{p, link} {
				if err := writeSnapshotBytes(name, []byte("new")); !errors.Is(err, errSnapshotConflict) {
					t.Fatalf("应拒绝 %q: %v", name, err)
				}
				assertFileMode(t, p, mode)
				if got, err := os.ReadFile(p); err != nil || string(got) != "old" {
					t.Fatalf("旧目标内容已变 %q: %v", got, err)
				}
			}
			assertSymlink(t, link, "snapshot")
			assertNoDriftxTemp(t, dir)
		})
	}
}
func TestNewFileMatches0644Create(t *testing.T) {
	dir := t.TempDir()
	ref := filepath.Join(dir, "ref")
	f, err := os.OpenFile(ref, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o644)
	if err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	refInfo, err := os.Lstat(ref)
	if err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(dir, "snap.json")
	if err := writeSnapshotBytes(p, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	got, err := os.Lstat(p)
	if err != nil {
		t.Fatal(err)
	}
	if got.Mode().Perm() != refInfo.Mode().Perm() {
		t.Fatalf("新文件权限 %o，同目录 0644 创建为 %o", got.Mode().Perm(), refInfo.Mode().Perm())
	}
	assertNoDriftxTemp(t, dir)
}

func assertFileMode(t *testing.T, path string, want os.FileMode) {
	t.Helper()
	fi, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode()&os.ModeSymlink != 0 {
		t.Fatalf("%s 是符号链接", path)
	}
	if fi.Mode().Perm() != want {
		t.Fatalf("%s 权限 %o，want %o", path, fi.Mode().Perm(), want)
	}
}

func TestDiffSidesRejectFifo(t *testing.T) {
	dir := t.TempDir()
	fifo := mkFifo(t, dir, "f")
	right := filepath.Join(dir, "b.json")
	if e := WriteDocument(right, Capture(testProbe())); e != nil {
		t.Fatal(e)
	}

	var leftErr *Error
	mustFinish(t, func() { _, leftErr = ReadDocument(fifo) })
	assertNotRegular(t, leftErr)
	if _, e := ReadDocument(right); e != nil {
		t.Fatal(e)
	}

	var rightErr *Error
	if _, e := ReadDocument(right); e != nil {
		t.Fatal(e)
	}
	mustFinish(t, func() { _, rightErr = ReadDocument(fifo) })
	assertNotRegular(t, rightErr)
	assertFifo(t, fifo)
	assertNoDriftxTemp(t, dir)
}

func TestSnapshotExistingFifoRejected(t *testing.T) {
	dir := t.TempDir()
	fifo := mkFifo(t, dir, "snap.fifo")
	var e *Error
	mustFinish(t, func() { e = WriteDocument(fifo, Capture(testProbe())) })
	assertNotRegular(t, e)
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(fifo, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errNotRegularFile) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	assertFifo(t, fifo)
	assertNoDriftxTemp(t, dir)
}

func TestSymlinkToFifoRejected(t *testing.T) {
	dir := t.TempDir()
	fifo := mkFifo(t, dir, "f")
	link := filepath.Join(dir, "link.json")
	if err := os.Symlink("f", link); err != nil {
		t.Fatal(err)
	}
	var readErr *Error
	mustFinish(t, func() { _, readErr = ReadDocument(link) })
	assertNotRegular(t, readErr)
	var writeErr *Error
	mustFinish(t, func() { writeErr = WriteDocument(link, Capture(testProbe())) })
	if writeErr == nil || writeErr.Code != CodeSnapshotConflict {
		t.Fatalf("应拒绝写入链接：%v", writeErr)
	}
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errSnapshotConflict) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	assertSymlink(t, link, "f")
	assertFifo(t, fifo)
	assertNoDriftxTemp(t, dir)
}

func TestSocketRejected(t *testing.T) {
	dir := t.TempDir()
	sock := mkSocket(t, dir, "snap.sock")

	var readErr *Error
	mustFinish(t, func() { _, readErr = ReadDocument(sock) })
	assertNotRegular(t, readErr)
	var writeErr *Error
	mustFinish(t, func() { writeErr = WriteDocument(sock, Capture(testProbe())) })
	assertNotRegular(t, writeErr)
	var toolErr *Error
	mustFinish(t, func() { _, toolErr = ReadToolsFile(sock) })
	assertNotRegular(t, toolErr)
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(sock, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errNotRegularFile) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	assertSocket(t, sock)
	assertNoDriftxTemp(t, dir)
}

func mkFifo(t *testing.T, dir, name string) string {
	t.Helper()
	path := filepath.Join(dir, name)
	if err := syscall.Mkfifo(path, 0o644); err != nil {
		t.Fatalf("mkfifo %s：%v", path, err)
	}
	return path
}

func mkSocket(t *testing.T, dir, name string) string {
	t.Helper()
	path := filepath.Join(dir, name)
	ln, err := net.Listen("unix", path)
	if err != nil {
		t.Fatalf("listen unix %s：%v", path, err)
	}
	t.Cleanup(func() { _ = ln.Close() })
	return path
}

func assertFifo(t *testing.T, path string) {
	t.Helper()
	fi, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode()&os.ModeNamedPipe == 0 {
		t.Fatalf("%s 不再是 FIFO：%v", path, fi.Mode())
	}
}

func assertSocket(t *testing.T, path string) {
	t.Helper()
	fi, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode()&os.ModeSocket == 0 {
		t.Fatalf("%s 不再是套接字：%v", path, fi.Mode())
	}
}
