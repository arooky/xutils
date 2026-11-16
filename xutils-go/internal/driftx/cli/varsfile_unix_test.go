//go:build unix

package cli

import (
	"net"
	"os"
	"path/filepath"
	"slices"
	"syscall"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func varsRunWithinLimit(t *testing.T, p core.Probe, args ...string) (string, string, int) {
	t.Helper()
	type result struct {
		out, err string
		code     int
	}
	done := make(chan result, 1)
	go func() {
		out, errb, exit := runCLIWith(p, args...)
		done <- result{out, errb, exit}
	}()
	select {
	case got := <-done:
		return got.out, got.err, got.code
	case <-time.After(2 * time.Second):
		t.Fatal("vars-file command blocked on non-regular file (must reject or ignore before open)")
		return "", "", -1
	}
}

func varsUnixSpecialPaths(t *testing.T, dir string) []string {
	t.Helper()
	fifo := filepath.Join(dir, "vars.fifo")
	if err := syscall.Mkfifo(fifo, 0o600); err != nil {
		t.Fatal(err)
	}
	socket := filepath.Join(dir, "vars.sock")
	listener, err := net.Listen("unix", socket)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = listener.Close() })
	subdir := filepath.Join(dir, "vars-dir")
	if err := os.Mkdir(subdir, 0o700); err != nil {
		t.Fatal(err)
	}
	paths := []string{fifo, socket, subdir}
	for _, target := range slices.Clone(paths) {
		link := filepath.Join(dir, filepath.Base(target)+".link")
		if err := os.Symlink(target, link); err != nil {
			t.Fatal(err)
		}
		paths = append(paths, link)
	}
	return paths
}

func varsAssertUnixSpecialsUnchanged(t *testing.T, paths []string) {
	t.Helper()
	for _, path := range paths {
		fi, err := os.Stat(path)
		if err != nil || fi.Mode().IsRegular() {
			t.Fatalf("vars special file was modified: path=%s info=%v error=%v", path, fi, err)
		}
		li, err := os.Lstat(path)
		if err != nil {
			t.Fatal(err)
		}
		if filepath.Ext(path) == ".link" {
			if li.Mode()&os.ModeSymlink == 0 {
				t.Fatalf("link replaced: %s", path)
			}
			target, err := os.Readlink(path)
			if err != nil || target != path[:len(path)-len(".link")] {
				t.Fatalf("link text changed: path=%s target=%s error=%v", path, target, err)
			}
		}
		if filepath.Ext(path) == ".fifo" && li.Mode()&os.ModeNamedPipe == 0 {
			t.Fatalf("FIFO replaced: %s", path)
		}
		if filepath.Ext(path) == ".sock" && li.Mode()&os.ModeSocket == 0 {
			t.Fatalf("socket replaced: %s", path)
		}
	}
}

func TestVarsUnixNonRegular(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Path: true}))
	paths := varsUnixSpecialPaths(t, dir)
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, path := range paths {
		for _, command := range []string{"snapshot", "check"} {
			for _, dryRun := range []bool{false, true} {
				p, calls := varsTrackedProbe()
				args := []string{"--json", command, "--scope", "path", "--probe-version", "--vars-file", path, base}
				if dryRun {
					args = append([]string{"--dry-run"}, args...)
				}
				out, errb, exit := varsRunWithinLimit(t, p, args...)
				env := decodeEnvelope(t, out)
				if exit != 3 || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeNotAFile {
					t.Fatalf("%s vars=%s dry=%t: exit=%d stdout=%q stderr=%q", command, path, dryRun, exit, out, errb)
				}
				assertVarsNoCapture(t, calls)
				varsAssertUnixSpecialsUnchanged(t, paths)
				varsAssertUnchanged(t, dir, base, before, names)
			}
		}
	}
}

func TestDiffVarsUnixNonRegular(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base := filepath.Join(dir, "env.json")
	writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Env: true}))
	paths := varsUnixSpecialPaths(t, dir)
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	for _, path := range paths {
		for _, flags := range [][]string{nil, {"--json"}, {"-q"}, {"-v"}, {"--json", "-v", "--dry-run"}} {
			p, calls := varsTrackedProbe()
			args := append(slices.Clone(flags), "diff", "--scope", "env", "--vars-file", path, base, base)
			out, errb, exit := varsRunWithinLimit(t, p, args...)
			if exit != 0 {
				t.Fatalf("diff must not open %s: exit=%d stdout=%q stderr=%q", path, exit, out, errb)
			}
			assertVarsNoCapture(t, calls)
			varsAssertUnixSpecialsUnchanged(t, paths)
			varsAssertUnchanged(t, dir, base, before, names)
		}
	}
}

func TestVarsFileUnixUnreadableIs5AndZeroCapture(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("permission contract must be tested as an ordinary user")
	}
	t.Setenv("NO_COLOR", "1")
	dir := t.TempDir()
	base, vars := filepath.Join(dir, "env.json"), filepath.Join(dir, "vars.txt")
	writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Path: true}))
	varsWriteFixture(t, vars, []byte("Custom\n"))
	before, names := mustRead(t, base), varsDirectoryNames(t, dir)
	if err := os.Chmod(vars, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(vars, 0o600) })
	for _, command := range []string{"snapshot", "check"} {
		p, calls := varsTrackedProbe()
		out, _, exit := runCLIWith(p, "--json", "--dry-run", command, "--scope", "path", "--vars-file", vars, base)
		env := decodeEnvelope(t, out)
		if exit != 5 || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodePermissionDenied {
			t.Fatalf("%s unreadable vars exit=%d envelope=%+v", command, exit, env)
		}
		assertVarsNoCapture(t, calls)
		varsAssertUnchanged(t, dir, base, before, names)
	}
	out, _, exit := runCLIWith(bombProbe(t), "--json", "diff", "--vars-file", vars, base, base)
	if exit != 0 || !decodeEnvelope(t, out).OK {
		t.Fatalf("diff opened unreadable vars: exit=%d %s", exit, out)
	}
	if err := os.Chmod(vars, 0o600); err != nil {
		t.Fatal(err)
	}
	if string(mustRead(t, vars)) != "Custom\n" {
		t.Fatal("vars permission failure changed input bytes")
	}
}
