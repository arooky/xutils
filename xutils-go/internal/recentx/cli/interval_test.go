package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/output"
)

func TestIntervalErrorsBeforeScan(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "missing")
	for _, args := range [][]string{
		{"--since="}, {"--until", "2026-02-29"}, {"--since", "2026-01-01T01:00:00"}, {"--since", "2026-12-01T02:03:04+24:00"},
		{"--since", "09:30", "--until", "09:30"}, {"--since", "23:30", "--until", "00:10"}, {"--until", "9999-12-31"}, {"--since", "9:00"}, {"--until", "24:00"}, {"--type", "dir"},
	} {
		out, _, code := runCLI(append(append([]string{"--json"}, args...), missing)...)
		want := "invalid_time_range"
		if args[0] == "--type" {
			want = "invalid_input"
		}
		var env output.Envelope
		if code != 3 || json.Unmarshal([]byte(out), &env) != nil || env.Result != nil || env.Error == nil || env.Error.Code != want {
			t.Fatalf("%v %d %s", args, code, out)
		}
	}
	if _, _, code := runCLI("--until"); code != 2 {
		t.Fatal(code)
	}
}

func TestIntervalOnDisk(t *testing.T) {
	root := t.TempDir()
	stamp := time.Date(2026, 12, 2, 0, 0, 0, 0, time.UTC)
	for i, name := range []string{"earlier", "first", "last", "later"} {
		path := filepath.Join(root, name)
		if e := os.WriteFile(path, nil, 0600); e != nil {
			t.Fatal(e)
		}
		tm := stamp.Add(time.Duration(i-1) * time.Hour)
		if e := os.Chtimes(path, tm, tm); e != nil {
			t.Fatal(e)
		}
	}
	args := []string{"--since", "2026-12-02T08:00:00+08:00", "--until", "2026-12-02T02:00:00Z", "--type", "file", root}
	out, err, code := runCLI(append([]string{"--json", "--group-by", "directory"}, args...)...)
	var env output.Envelope
	if code != 0 || json.Unmarshal([]byte(out), &env) != nil || env.Result == nil || env.Result.Count != 2 || env.Result.Since == nil || env.Result.Until == nil || !env.Result.Since.Equal(stamp) || !env.Result.Until.Equal(stamp.Add(2*time.Hour)) {
		t.Fatalf("%d %s %s", code, out, err)
	}
	out, err, code = runCLI(append([]string{"-0", "--top", "1"}, args...)...)
	if code != 0 || out != filepath.Join(root, "last")+"\x00" {
		t.Fatalf("%d %q %s", code, out, err)
	}
	out, _, code = runCLI("--json", root)
	if code != 0 || strings.Contains(out, "\"since\"") || strings.Contains(out, "\"until\"") {
		t.Fatal(out)
	}
	help, _, _ := runCLI("--help")
	t.Chdir(root)
	for _, example := range []string{"--since 2026-12-01 --until 2026-12-12 .", "--since 09:00 --until 12:00 --type file ."} {
		if _, _, code := runCLI(strings.Fields(example)...); code != 0 || !strings.Contains(help, "recentx "+example) {
			t.Fatal(example, code)
		}
	}
}
