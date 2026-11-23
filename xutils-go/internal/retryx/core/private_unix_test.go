//go:build unix

package core

import (
	"os"
	"testing"
)

func TestPrivateHistoryUnixPermissions(t *testing.T) {
	report := NewRetryReport(3, "constant", 1, t.TempDir())
	defer report.Close()
	for i := 1; i <= 2; i++ {
		if err := report.AppendAttempt(AttemptRecord{Attempt: i}); err != nil {
			t.Fatal(err)
		}
	}
	for path, permission := range map[string]os.FileMode{report.history.dir: 0700, report.history.file.Name(): 0600} {
		info, err := os.Stat(path)
		if err != nil || info.Mode().Perm() != permission {
			t.Fatalf("私有权限错误：path=%s info=%v err=%v", path, info, err)
		}
	}
}
