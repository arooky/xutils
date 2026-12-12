package cli

import (
	"os"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestUnixParentAfterLink(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Unix 逐段路径解析")
	}
	t.Chdir(t.TempDir())
	const root = "link/../data"
	for _, d := range []string{"real/target", "real/data/sub", "data/sub"} {
		if err := os.MkdirAll(d, 0700); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.Symlink("real/target", "link"); err != nil {
		t.Fatal(err)
	}
	for name, body := range map[string]string{"real/data/sub/x": "", "real/data/sub/y": "", "data/sub/x": "", "data/sub/z": ""} {
		if err := os.WriteFile(name, []byte(body), 0600); err != nil {
			t.Fatal(err)
		}
	}
	for _, p := range []string{"real/data/sub/x", "data/sub/z"} {
		when := time.Date(2026, 12, 12, 2, 0, 0, 0, time.UTC)
		if err := os.Chtimes(p, when, when); err != nil {
			t.Fatal(err)
		}
	}
	for _, p := range []string{"real/data/sub/y", "data/sub/x"} {
		when := time.Date(2026, 12, 12, 1, 0, 0, 0, time.UTC)
		if err := os.Chtimes(p, when, when); err != nil {
			t.Fatal(err)
		}
	}
	out, diag, code := runCLI("--zero", "--max-depth", "1", "--since", "2026-12-12T09:00:00+08:00", "--until", "2026-12-12T10:00:00+08:00", root)
	if code != 0 || diag != "" || out != root+"/sub/y\x00" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	out, diag, code = runCLI("--json", "--group-by", "directory", "--exclude", "sub/x", root+"/")
	if code != 0 || diag != "" || !strings.Contains(out, `"dir": "link/../data/sub"`) || !strings.Contains(out, `"path": "link/../data/sub/y"`) || strings.Contains(out, "sub/z") {
		t.Fatal(out, diag)
	}
}
