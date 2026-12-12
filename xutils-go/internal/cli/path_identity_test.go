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
	for name, body := range map[string]string{"real/data/sub/x": "123", "real/data/sub/y": "", "data/sub/x": "wrong file", "data/sub/z": ""} {
		if err := os.WriteFile(name, []byte(body), 0600); err != nil {
			t.Fatal(err)
		}
	}
	for _, jobs := range []string{"1", "3"} {
		args := []string{"--jobs", jobs, "--exclude", "sub/y", "--max-depth", "1", "--top-files", "2", "--dedupe-hardlinks"}
		for _, tc := range []struct {
			input string
			paths []string
		}{{"", []string{root}}, {root + "\n", []string{"-"}}, {root + "\x00", []string{"--read0", "-"}}} {
			env, diag, code := runTopJSON(t, tc.input, append(args, tc.paths...)...)
			if code != 0 || diag != "" || env.Result == nil || len(env.Result.Paths) != 1 {
				t.Fatalf("%d %q %+v", code, diag, env)
			}
			r := env.Result.Paths[0]
			if r.Path != root || r.Bytes != 3 || r.Files != 1 || len(r.Children) != 1 || r.Children[0].Path != root+"/sub" || r.TopFiles == nil || len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Path != root+"/sub/x" {
				t.Errorf("jobs=%s %q %+v", jobs, tc.input, r)
			}
		}
		out, diag, code := runCLI(t, append(args, root)...)
		if code != 0 || diag != "" || !strings.Contains(out, root+"/sub/x") {
			t.Errorf("%d %q %q", code, out, diag)
		}
	}
}
