package cli

import (
	"bytes"
	"os"
	"strings"
	"testing"
)

func TestSizexCompletion(t *testing.T) {
	help, _, _ := runCLI(t, "--help")
	if !strings.Contains(help, "\n    sizex --completion bash\n") {
		t.Fatal("帮助缺少补全示例")
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		var out, diag bytes.Buffer
		code := runWith([]string{"--completion", shell}, &out, &diag, topNoRead{t}, false, false)
		if code != 0 || diag.Len() != 0 || !strings.HasSuffix(out.String(), "\n") {
			t.Fatalf("补全 %s：code=%d stderr=%q", shell, code, diag.String())
		}
		for _, flag := range []string{"--completion", "--json", "--jobs", "--read0", "--top-by", "--dedupe-hardlinks", "--disk-usage", "-d", "-L", "-V"} {
			if !strings.Contains(out.String(), flag) {
				t.Errorf("%s 缺选项 %s", shell, flag)
			}
		}
		equiv, diag2, status := runCLI(t, "--completion="+shell)
		if status != 0 || diag2 != "" || equiv != out.String() {
			t.Errorf("%s 等号形式有差异", shell)
		}
	}
	for _, args := range [][]string{
		{"--completion"}, {"--completion", "fish"}, {"--completion="}, {"--completion", "pwsh", "-"},
		{"--json", "--completion=zsh"}, {"--completion", "bash", "--help"}, {"--completion=bash", "--completion=bash"},
		{"--completion=zsh", "--"}, {"--completion", "bash", "."},
	} {
		var out, diag bytes.Buffer
		if code := runWith(args, &out, &diag, topNoRead{t}, false, false); code != 2 || out.Len() != 0 || !strings.Contains(diag.String(), "--completion") {
			t.Errorf("%q 意外结果：code=%d stderr=%q", args, code, diag.String())
		}
	}
	t.Chdir(t.TempDir())
	if err := os.WriteFile("--completion", []byte("abc"), 0600); err != nil {
		t.Fatal(err)
	}
	if out, diag, code := runCLI(t, "--bytes", "--", "--completion"); code != 0 || diag != "" || out != "3\t--completion\n" {
		t.Fatalf("路径边界：%d %q %q", code, out, diag)
	}
}
