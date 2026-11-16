//go:build unix

package core

import (
	"bytes"
	"os"
	"path/filepath"
	"slices"
	"testing"
)

func TestReadVarsUnixNonRegular(t *testing.T) {
	dir := t.TempDir()
	fifo := mkFifo(t, dir, "vars.fifo")
	socket := mkSocket(t, dir, "vars.sock")
	subdir := filepath.Join(dir, "vars-dir")
	if err := os.Mkdir(subdir, 0o700); err != nil {
		t.Fatal(err)
	}
	for _, target := range []string{fifo, socket, subdir} {
		link := filepath.Join(dir, filepath.Base(target)+".link")
		if err := os.Symlink(target, link); err != nil {
			t.Fatal(err)
		}
		for _, path := range []string{target, link} {
			t.Run(filepath.Base(path), func(t *testing.T) {
				var e *Error
				mustFinish(t, func() { _, e = ReadVarsFile(path) })
				assertNotRegular(t, e)
				fi, err := os.Stat(path)
				if err != nil || fi.Mode().IsRegular() {
					t.Fatalf("must still be non-regular after rejection: path=%s info=%v error=%v", path, fi, err)
				}
				assertFifo(t, fifo)
				assertSocket(t, socket)
				assertSymlink(t, link, target)
				assertNoDriftxTemp(t, dir)
			})
		}
	}
}

func TestReadVarsFileUnixFollowsRegularSymlinkButRejectsDangling(t *testing.T) {
	dir := t.TempDir()
	target := filepath.Join(dir, "vars.txt")
	link := filepath.Join(dir, "vars.link")
	if err := os.WriteFile(target, []byte("HOME\nCustom\nCustom\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink(target, link); err != nil {
		t.Fatal(err)
	}
	got, e := ReadVarsFile(link)
	if e != nil || !slices.Equal(got, []string{"HOME", "Custom", "Custom"}) {
		t.Fatalf("regular symlink names=%q error=%v", got, e)
	}
	assertSymlink(t, link, target)
	missing := filepath.Join(dir, "missing.txt")
	dangling := filepath.Join(dir, "dangling.link")
	if err := os.Symlink(missing, dangling); err != nil {
		t.Fatal(err)
	}
	_, e = ReadVarsFile(dangling)
	if e == nil || e.Code != CodeNotFound || ExitCodeFor(e) != 4 {
		t.Fatalf("dangling vars link: %#v", e)
	}
	assertSymlink(t, dangling, missing)
}

func TestReadVarsFileUnixPermissionDenied(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("permission contract must be tested as an ordinary user")
	}
	dir := t.TempDir()
	path := filepath.Join(dir, "vars.txt")
	raw := []byte("Custom\n")
	if err := os.WriteFile(path, raw, 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(path, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(path, 0o600) })
	_, e := ReadVarsFile(path)
	if e == nil || e.Code != CodePermissionDenied || ExitCodeFor(e) != 5 {
		t.Fatalf("unreadable vars should be permission_denied / 5: %#v", e)
	}
	if err := os.Chmod(path, 0o600); err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(path)
	if err != nil || !bytes.Equal(got, raw) {
		t.Fatalf("permission failure changed input: bytes=%q error=%v", got, err)
	}
	assertNoDriftxTemp(t, dir)
}
