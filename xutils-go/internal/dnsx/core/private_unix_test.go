//go:build unix

package core

import (
	"context"
	"os"
	"testing"
)

func TestPrivateSpoolAndStageUnixPermissions(t *testing.T) {
	s := newRecordStore(context.Background(), 1, t.TempDir())
	defer s.close()
	if e := s.append([]byte("synthetic"), 1); e != nil {
		t.Fatal(e)
	}
	f, e := s.newStage()
	if e != nil {
		t.Fatal(e)
	}
	defer func() { _ = f.Close(); _ = os.Remove(f.Name()) }()
	for p, mode := range map[string]os.FileMode{s.dir: 0700, s.file.Name(): 0600, f.Name(): 0600} {
		fi, e := os.Stat(p)
		if e != nil || fi.Mode().Perm() != mode {
			t.Fatalf("%s权限非%o：%v %v", p, mode, fi, e)
		}
	}
}
