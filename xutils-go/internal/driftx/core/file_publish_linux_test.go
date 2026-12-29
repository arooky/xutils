package core

import (
	"errors"
	"os"
	"path/filepath"
	"testing"

	"golang.org/x/sys/unix"
)

func TestSnapshotRenameUnsupported(t *testing.T) {
	for _, reason := range []error{unix.ENOSYS, unix.EINVAL, unix.EOPNOTSUPP} {
		t.Run(reason.Error(), func(t *testing.T) {
			dir := t.TempDir()
			draft, dest := filepath.Join(dir, "draft"), filepath.Join(dir, "saved")
			if err := os.WriteFile(draft, []byte("first"), 0600); err != nil {
				t.Fatal(err)
			}
			if err := finishSnapshotRename(draft, dest, reason); err != nil {
				t.Fatal(err)
			}
			if _, err := os.Lstat(draft); !errors.Is(err, os.ErrNotExist) {
				t.Fatalf("发布后仍有临时文件 %v", err)
			}
			if err := os.WriteFile(draft, []byte("next"), 0600); err != nil {
				t.Fatal(err)
			}
			if err := finishSnapshotRename(draft, dest, reason); !errors.Is(err, os.ErrExist) {
				t.Fatalf("未能拒绝已有目标 %v", err)
			}
			if got, err := os.ReadFile(dest); err != nil || string(got) != "first" {
				t.Fatalf("旧快照已变 %q %v", got, err)
			}
			link := filepath.Join(dir, "link")
			if err := os.Symlink("missing", link); err != nil {
				t.Fatal(err)
			}
			if err := finishSnapshotRename(draft, link, reason); !errors.Is(err, os.ErrExist) {
				t.Fatalf("未能拒绝断链 %v", err)
			}
			assertSymlink(t, link, "missing")
			for _, denied := range []error{unix.EACCES, unix.EEXIST} {
				if err := finishSnapshotRename(draft, filepath.Join(dir, "unused"), denied); err != denied {
					t.Fatalf("不得重试其他错误 %v", err)
				}
			}
		})
	}
}
