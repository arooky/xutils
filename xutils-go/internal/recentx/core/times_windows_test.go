//go:build windows

package core

import (
	"io/fs"
	"syscall"
	"testing"
	"time"
)

// ftInfo 只提供测试用的 Win32FileAttributeData，ModTime 故意是零值。
// 若 fileTimes 回退到 ModTime，期望字面量对不上。
type ftInfo struct {
	sys *syscall.Win32FileAttributeData
}

func (ftInfo) Name() string       { return "a.txt" }
func (ftInfo) Size() int64        { return 1 }
func (ftInfo) Mode() fs.FileMode  { return 0o644 }
func (ftInfo) ModTime() time.Time { return time.Time{} }
func (ftInfo) IsDir() bool        { return false }
func (f ftInfo) Sys() any         { return f.sys }

// filetimeFromUTC 用 Unix 秒和纳秒余数合成 FILETIME，不调用 Filetime.Nanoseconds。
func filetimeFromUTC(t time.Time) syscall.Filetime {
	const ticksPerSec int64 = 10_000_000
	const unixEpochTicks int64 = 116444736000000000
	ticks := t.UTC().Unix()*ticksPerSec + int64(t.UTC().Nanosecond())/100 + unixEpochTicks
	u := uint64(ticks)
	return syscall.Filetime{
		LowDateTime:  uint32(u),
		HighDateTime: uint32(u >> 32),
	}
}

func TestFileTimesWindowsFieldsAvoidNanosecondOverflow(t *testing.T) {
	cases := []struct {
		name string
		when time.Time
		want string
	}{
		{"windows-epoch", time.Date(1601, 1, 1, 0, 0, 0, 0, time.UTC), "1601-01-01T00:00:00Z"},
		{"year-1602", time.Date(1602, 1, 1, 0, 0, 0, 0, time.UTC), "1602-01-01T00:00:00Z"},
		{"before-unix-100ns", time.Date(1969, 12, 31, 23, 59, 59, 999999900, time.UTC), "1969-12-31T23:59:59.9999999Z"},
		{"unix-epoch", time.Date(1970, 1, 1, 0, 0, 0, 0, time.UTC), "1970-01-01T00:00:00Z"},
		{"after-unix-100ns", time.Date(1970, 1, 1, 0, 0, 0, 100, time.UTC), "1970-01-01T00:00:00.0000001Z"},
		{"modern-100ns", time.Date(2024, 6, 1, 0, 0, 30, 100, time.UTC), "2024-06-01T00:00:30.0000001Z"},
		{"beyond-int64-unix-nano", time.Date(2500, 1, 1, 0, 0, 0, 0, time.UTC), "2500-01-01T00:00:00Z"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			ft := filetimeFromUTC(c.when)
			mt, at, ct := fileTimes(ftInfo{sys: &syscall.Win32FileAttributeData{
				LastWriteTime: ft,
				LastAccessTime: ft,
				CreationTime:   ft,
			}})
			for _, pair := range []struct {
				field string
				got   time.Time
			}{
				{"mtime", mt},
				{"atime", at},
				{"ctime", ct},
			} {
				if pair.got.Location() != time.UTC {
					t.Errorf("%s 时区 = %s，期望 UTC", pair.field, pair.got.Location())
				}
				if got := pair.got.Format(time.RFC3339Nano); got != c.want {
					t.Errorf("%s = %s，期望 %s", pair.field, got, c.want)
				}
				if !pair.got.Equal(c.when) {
					t.Errorf("%s 瞬时 = %s，期望 %s", pair.field, pair.got.Format(time.RFC3339Nano), c.when.Format(time.RFC3339Nano))
				}
			}
		})
	}
}

func TestFileTimesWindowsConvertsFieldsIndependently(t *testing.T) {
	mtime := time.Date(1602, 1, 1, 0, 0, 0, 0, time.UTC)
	atime := time.Date(1970, 1, 1, 0, 0, 0, 100, time.UTC)
	ctime := time.Date(2500, 1, 1, 0, 0, 0, 0, time.UTC)
	mt, at, ct := fileTimes(ftInfo{sys: &syscall.Win32FileAttributeData{
		LastWriteTime:  filetimeFromUTC(mtime),
		LastAccessTime: filetimeFromUTC(atime),
		CreationTime:   filetimeFromUTC(ctime),
	}})
	if got := mt.Format(time.RFC3339Nano); got != "1602-01-01T00:00:00Z" {
		t.Errorf("mtime = %s，期望 1602-01-01T00:00:00Z", got)
	}
	if got := at.Format(time.RFC3339Nano); got != "1970-01-01T00:00:00.0000001Z" {
		t.Errorf("atime = %s，期望 1970-01-01T00:00:00.0000001Z", got)
	}
	if got := ct.Format(time.RFC3339Nano); got != "2500-01-01T00:00:00Z" {
		t.Errorf("ctime = %s，期望 2500-01-01T00:00:00Z", got)
	}
}
