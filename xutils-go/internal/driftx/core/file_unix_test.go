//go:build unix

package core

import (
	"bytes"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"testing"
	"time"
)

func TestOverwriteKeeps0600(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "snap.json")
	old := []byte("OLD-SNAPSHOT\n")
	if err := os.WriteFile(p, old, 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(p, 0o600); err != nil {
		t.Fatal(err)
	}
	assertReplaceTempMode(t, 0o600)
	if err := writeSnapshotBytes(p, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertFileMode(t, p, 0o600)
	got, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("内容 %q", got)
	}
	assertNoDriftxTemp(t, dir)
}

func TestOverwriteKeeps0644(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "snap.json")
	if err := os.WriteFile(p, []byte("OLD-SNAPSHOT\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(p, 0o644); err != nil {
		t.Fatal(err)
	}
	assertReplaceTempMode(t, 0o644)
	if err := writeSnapshotBytes(p, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertFileMode(t, p, 0o644)
	assertNoDriftxTemp(t, dir)
}

func TestRelativeSymlinkOverwriteKeeps0600(t *testing.T) {
	root := t.TempDir()
	dataDir := filepath.Join(root, "data")
	linkDir := filepath.Join(root, "links")
	if err := os.Mkdir(dataDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.Mkdir(linkDir, 0o755); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(dataDir, "snap.json")
	if err := os.WriteFile(target, []byte("OLD-SNAPSHOT\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(target, 0o600); err != nil {
		t.Fatal(err)
	}
	link := filepath.Join(linkDir, "snap.json")
	rel := filepath.Join("..", "data", "snap.json")
	if err := os.Symlink(rel, link); err != nil {
		t.Fatal(err)
	}
	assertReplaceTempMode(t, 0o600)
	if err := writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")); err != nil {
		t.Fatal(err)
	}
	assertSymlink(t, link, rel)
	assertFileMode(t, target, 0o600)
	got, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, []byte("NEW-SNAPSHOT\n")) {
		t.Fatalf("目标 %q", got)
	}
	assertNoDriftxTemp(t, dataDir)
	assertNoDriftxTemp(t, linkDir)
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

func assertReplaceTempMode(t *testing.T, want os.FileMode) {
	t.Helper()
	orig := replaceSnapshot
	replaceSnapshot = func(tmp, dest string) error {
		fi, err := os.Lstat(tmp)
		if err != nil {
			t.Errorf("临时文件：%v", err)
		} else if fi.Mode().Perm() != want {
			t.Errorf("临时文件权限 %o，want %o", fi.Mode().Perm(), want)
		}
		return orig(tmp, dest)
	}
	t.Cleanup(func() { replaceSnapshot = orig })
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

func TestWriteDotDotThroughIntermediateSymlinkPOSIX(t *testing.T) {
	_, link, realTarget, wrong, before := setupDotDotLink(t)
	newBytes := []byte("NEW-SNAPSHOT\n")
	if err := writeSnapshotBytes(link, newBytes); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Lstat(wrong); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("错误位置 ./t.json 被创建或覆盖：%v", err)
	}
	got, err := os.ReadFile(realTarget)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, newBytes) {
		t.Fatalf("real/t.json = %q", got)
	}
	via, err := os.ReadFile(link)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(via, newBytes) {
		t.Fatalf("内核经链接读到 %q，want 新快照", via)
	}
	after, err := os.Readlink(link)
	if err != nil {
		t.Fatal(err)
	}
	if after != before {
		t.Fatalf("链接文本 %q，原来 %q", after, before)
	}
}

const nonRegularLimit = 2 * time.Second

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
	assertNotRegular(t, writeErr)
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(link, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errNotRegularFile) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	assertSymlink(t, link, "f")
	assertFifo(t, fifo)
	assertNoDriftxTemp(t, dir)
}

func TestDevNullRejected(t *testing.T) {
	const devNull = "/dev/null"
	before := driftxTempNames(t, "/dev")
	t.Cleanup(func() { removeNewDriftxTemps(t, "/dev", before) })

	var readErr *Error
	mustFinish(t, func() { _, readErr = ReadDocument(devNull) })
	assertNotRegular(t, readErr)
	var writeErr *Error
	mustFinish(t, func() { writeErr = WriteDocument(devNull, Capture(testProbe())) })
	assertNotRegular(t, writeErr)
	var werr error
	mustFinish(t, func() { werr = writeSnapshotBytes(devNull, []byte("NEW-SNAPSHOT\n")) })
	if !errors.Is(werr, errNotRegularFile) {
		t.Fatalf("writeSnapshotBytes: %v", werr)
	}
	fi, err := os.Lstat(devNull)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode().IsRegular() {
		t.Fatalf("/dev/null 变成普通文件：%v", fi.Mode())
	}
	after := driftxTempNames(t, "/dev")
	if len(after) != len(before) {
		t.Fatalf("/dev 出现临时文件：before=%v after=%v", before, after)
	}
}

func mkFifo(t *testing.T, dir, name string) string {
	t.Helper()
	path := filepath.Join(dir, name)
	if err := syscall.Mkfifo(path, 0o644); err != nil {
		t.Fatalf("mkfifo %s：%v", path, err)
	}
	return path
}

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

func driftxTempNames(t *testing.T, dir string) []string {
	t.Helper()
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	var names []string
	for _, ent := range entries {
		name := ent.Name()
		if strings.Contains(name, ".driftx-") && strings.HasSuffix(name, ".tmp") {
			names = append(names, name)
		}
	}
	return names
}

func removeNewDriftxTemps(t *testing.T, dir string, before []string) {
	t.Helper()
	keep := map[string]struct{}{}
	for _, name := range before {
		keep[name] = struct{}{}
	}
	for _, name := range driftxTempNames(t, dir) {
		if _, ok := keep[name]; ok {
			continue
		}
		_ = os.Remove(filepath.Join(dir, name))
	}
}
