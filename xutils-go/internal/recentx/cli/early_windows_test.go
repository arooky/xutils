//go:build windows

package cli

import (
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"testing"
	"time"
)

const fileWriteAttributes = 0x00000100

// filetimeFromUTC 用秒和 100ns 余数合成 FILETIME，避开 UnixNano 溢出。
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

func setMtimeFiletime(path string, mtime syscall.Filetime) error {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return err
	}
	h, err := syscall.CreateFile(
		p,
		fileWriteAttributes,
		syscall.FILE_SHARE_READ|syscall.FILE_SHARE_WRITE|syscall.FILE_SHARE_DELETE,
		nil,
		syscall.OPEN_EXISTING,
		syscall.FILE_ATTRIBUTE_NORMAL,
		0,
	)
	if err != nil {
		return err
	}
	defer syscall.CloseHandle(h)
	return syscall.SetFileTime(h, nil, nil, &mtime)
}

func TestEarlyMtimeExcludedFromWithinOneSecond(t *testing.T) {
	root := t.TempDir()
	path := filepath.Join(root, "ancient.txt")
	if err := os.WriteFile(path, []byte("old"), 0o644); err != nil {
		t.Fatal(err)
	}
	wantFT := filetimeFromUTC(time.Date(1602, 1, 1, 0, 0, 0, 0, time.UTC))
	if err := setMtimeFiletime(path, wantFT); err != nil {
		t.Fatalf("SetFileTime: %v", err)
	}
	info, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	data, ok := info.Sys().(*syscall.Win32FileAttributeData)
	if !ok {
		t.Fatal("Sys 不是 Win32FileAttributeData")
	}
	if data.LastWriteTime.LowDateTime != wantFT.LowDateTime || data.LastWriteTime.HighDateTime != wantFT.HighDateTime {
		t.Fatalf("读回 LastWriteTime = %+v，写入 %+v", data.LastWriteTime, wantFT)
	}

	out, errb, exit := runCLI("--json", "--within", "1s", root)
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%q stdout=%s", exit, errb, out)
	}
	if errb != "" {
		t.Fatalf("成功扫描不应写 stderr：%q", errb)
	}
	if !strings.Contains(out, `"ok": true`) || !strings.Contains(out, `"count": 0`) {
		t.Fatalf("早期文件不应命中 --within 1s：%s", out)
	}
	if strings.Contains(out, "ancient.txt") || strings.Contains(out, "2186-") {
		t.Fatalf("溢出后的时间被当成最近文件：%s", out)
	}

	out, errb, exit = runCLI("--json", root)
	if exit != 0 {
		t.Fatalf("exit=%d stderr=%q stdout=%s", exit, errb, out)
	}
	if errb != "" {
		t.Fatalf("成功扫描不应写 stderr：%q", errb)
	}
	const wantStamp = `"mtime": "1602-01-01T00:00:00Z"`
	if !strings.Contains(out, wantStamp) || !strings.Contains(out, "ancient.txt") {
		t.Fatalf("JSON 应给出早期 mtime 字面量，得到 %s", out)
	}
	if strings.Contains(out, "2186-") {
		t.Fatalf("不应出现纳秒溢出后的 2186 年：%s", out)
	}

	human, errb, exit := runCLI(root)
	if exit != 0 {
		t.Fatalf("人类轨 exit=%d stderr=%q stdout=%s", exit, errb, human)
	}
	if !strings.Contains(human, "1602-01-01T00:00:00Z\t") || strings.Contains(human, "2186-") {
		t.Fatalf("人类轨第一列应是 1602，得到 %q", human)
	}
}
