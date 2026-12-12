package cli

import (
	"os"
	"runtime"
	"strings"
	"testing"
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
	out, diag, code := runCLI("--zero", "--exclude", "sub/y", "--max-depth", "1", root, "data", "./data", root)
	if code != 0 || diag != "" || out != "data/sub/x\x00data/sub/z\x00link/../data/sub/x\x00" {
		t.Fatalf("%d %q %q", code, out, diag)
	}
	for _, flag := range []string{"-q", "--json"} {
		out, diag, code = runCLI(flag, root+"/")
		if code != 0 || diag != "" || !strings.Contains(out, root+"/sub/y") || !strings.Contains(out, root+"/sub/x") || strings.Contains(out, "sub/z") {
			t.Fatalf("%d %q %q", code, out, diag)
		}
	}
}
