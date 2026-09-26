//go:build darwin

package core

import (
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func TestFileTimesCtimeIsStatCtim(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "a.txt")
	if err := os.WriteFile(p, []byte("a"), 0o644); err != nil {
		t.Fatal(err)
	}
	past := time.Now().UTC().Add(-48 * time.Hour).Truncate(time.Second)
	if !trySetAtimeMtime(p, past, past) {
		t.Skip("无法设置 atime/mtime，不能把 mtime 与 ctime 分开")
	}
	info, err := os.Lstat(p)
	if err != nil {
		t.Fatal(err)
	}
	st, ok := info.Sys().(*syscall.Stat_t)
	if !ok {
		t.Fatal("Sys 不是 Stat_t")
	}
	want := time.Unix(st.Ctimespec.Sec, st.Ctimespec.Nsec).UTC()
	mt, _, ct := fileTimes(info)
	if !ct.Equal(want) {
		t.Fatalf("ctime 应等于 stat.ctimespec %s，得到 %s（不是 birth time）", want, ct)
	}
	if ct.Equal(mt) {
		t.Log("本次 ctime 与 mtime 相同；已核对 fileTimes 读取的是 ctimespec")
	}
}
