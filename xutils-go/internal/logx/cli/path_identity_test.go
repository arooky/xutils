package cli

import (
	"bytes"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestDashFileInDirectoryIsNotStdin(t *testing.T) {
	t.Chdir(t.TempDir())
	writeFile(t, "-", "INFO 文件内容\n")
	disk := "." + string(filepath.Separator) + "-"
	for _, args := range [][]string{{"--json", "."}, {"--json", "-f", "--idle-timeout", "100ms", "."}} {
		reader := new(countingReader)
		out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Unix(1, 0)), reader, args...)
		if reader.reads != 0 || code != 0 || diag != "" {
			t.Fatalf("%v 读 stdin %d 次，退出 %d：%s%s", args, reader.reads, code, out, diag)
		}
		r := decodeEnvelope(t, out).Result
		if r == nil || len(r.Events) != 1 || r.Events[0].Path != disk || r.Events[0].Message != "文件内容" {
			t.Fatal(out)
		}
	}
	out, diag, code := runCLIStdin(bytes.NewReader([]byte("INFO 管道\n")), "-q", "-")
	if code != 0 || diag != "" || out != "管道\n" {
		t.Fatal(out, diag)
	}
}

func TestUnixParentAfterLink(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Unix 逐段路径解析")
	}
	t.Chdir(t.TempDir())
	for _, dir := range []string{"data/sub", "real/data/sub", "real/target"} {
		if err := os.MkdirAll(dir, 0700); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.Symlink("real/target", "link"); err != nil {
		t.Fatal(err)
	}
	writeFile(t, "data/sub/a.log", "INFO 错误对象")
	writeFile(t, "real/data/sub/a.log", "INFO 正确对象")
	writeFile(t, "real/data/sub/b.log", "INFO 排除")
	const root = "link/../data"
	for _, args := range [][]string{{"--json", "--exclude", "sub/b.log", root}, {"--json", "--exclude", "sub/b.log", "-f", "--idle-timeout", "100ms", root}} {
		out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Unix(1, 0)), strings.NewReader(""), args...)
		if code != 0 || diag != "" {
			t.Fatal(out, diag)
		}
		r := decodeEnvelope(t, out).Result
		if r == nil || len(r.Events) != 1 || r.Events[0].Path != root+"/sub/a.log" || r.Events[0].Message != "正确对象" {
			t.Fatal(out)
		}
	}
}
