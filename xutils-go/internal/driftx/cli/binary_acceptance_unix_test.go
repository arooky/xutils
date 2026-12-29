//go:build unix

package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

func TestBinaryAcceptanceUnixFilesAndPermissions(t *testing.T) {
	if os.Geteuid() == 0 {
		t.Fatal("专项权限验收必须普通用户运行")
	}
	h := newAcceptance(t)
	h.run(0, "snapshot", "--scope", "path", "base.json")
	paths := varsUnixSpecialPaths(t, h.dir)
	for _, path := range paths {
		for _, args := range [][]string{
			{"snapshot", "--scope", "path", path},
			{"check", "--scope", "path", path},
			{"diff", path, "base.json"}, {"diff", "base.json", path},
			{"snapshot", "--scope", "path", "--tools-file", path, "unused.json"},
			{"check", "--scope", "path", "--tools-file", path, "base.json"},
			{"snapshot", "--scope", "path", "--vars-file", path, "unused.json"},
			{"check", "--scope", "path", "--vars-file", path, "base.json"},
		} {
			code := "not_a_file"
			if args[0] == "snapshot" && args[len(args)-1] == path {
				if fi, err := os.Lstat(path); err == nil && fi.Mode()&os.ModeSymlink != 0 {
					code = "snapshot_conflict"
				}
			}
			acceptanceJSON(t, h.run(3, append([]string{"--json"}, args...)...), code)
		}
		h.run(0, "diff", "--vars-file", path, "--tools-file", path, "base.json", "base.json")
	}
	varsAssertUnixSpecialsUnchanged(t, paths)
	private := h.write("private.json", []byte("旧合成快照"))
	if err := os.Chmod(private, 0o600); err != nil {
		t.Fatal(err)
	}
	acceptanceJSON(t, h.run(3, "--json", "snapshot", "--scope", "path", "private.json"), "snapshot_conflict")
	fi, err := os.Stat(private)
	if err != nil || fi.Mode().Perm() != 0o600 {
		t.Fatalf("0600被放宽：%v %v", fi, err)
	}
	link := filepath.Join(h.dir, "private.link")
	if err := os.Symlink("private.json", link); err != nil {
		t.Fatal(err)
	}
	acceptanceJSON(t, h.run(3, "--json", "snapshot", "--scope", "path", link), "snapshot_conflict")
	if got, err := os.ReadFile(private); err != nil || string(got) != "旧合成快照" {
		t.Fatal("原文件内容已变")
	}
	if text, err := os.Readlink(link); err != nil || text != "private.json" {
		t.Fatal("文件链接被替换")
	}
	fi, err = os.Stat(private)
	if err != nil || fi.Mode().Perm() != 0o600 {
		t.Fatal("链接覆盖放宽权限")
	}
	secret := h.write("unreadable", []byte("合成输入"))
	if err := os.Chmod(secret, 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(secret, 0o600) })
	for _, args := range [][]string{{"check", secret}, {"diff", secret, "base.json"}, {"snapshot", "--tools-file", secret, "unused.json"}, {"snapshot", "--vars-file", secret, "unused.json"}, {"check", "--vars-file", secret, "base.json"}, {"check", "--tools-file", secret, "base.json"}} {
		acceptanceJSON(t, h.run(5, append([]string{"--json"}, args...)...), "permission_denied")
	}
	h.run(0, "diff", "--vars-file", secret, "base.json", "base.json")
	locked := filepath.Join(h.dir, "locked")
	if err := os.Mkdir(locked, 0o700); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(locked, "old.json")
	old := []byte("必须保留的旧字节")
	if err := os.WriteFile(target, old, 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(locked, 0o500); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chmod(locked, 0o700) })
	acceptanceJSON(t, h.run(3, "--json", "snapshot", "--scope", "path", target), "snapshot_conflict")
	acceptanceJSON(t, h.run(5, "--json", "snapshot", "--scope", "path", filepath.Join(locked, "new.json")), "permission_denied")
	got, err := os.ReadFile(target)
	if err != nil || !bytes.Equal(got, old) {
		t.Fatal("失败改写旧字节")
	}
	for _, dir := range []string{h.dir, locked} {
		matches, err := filepath.Glob(filepath.Join(dir, ".driftx-*.tmp"))
		if err != nil || len(matches) != 0 {
			t.Fatalf("残留临时文件：%v %v", matches, err)
		}
	}
}
