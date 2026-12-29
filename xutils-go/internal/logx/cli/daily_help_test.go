package cli

import (
	"bytes"
	"strings"
	"testing"
)

func TestDailyHelpAndUnknownOption(t *testing.T) {
	help, diagnostic, code := runCLI("--help")
	short, errb, status := runCLI("-h")
	if code != 0 || status != 0 || diagnostic != "" || errb != "" || help == short ||
		!strings.Contains(help, "--ratio-field") || !strings.Contains(short, "logx --help") ||
		!strings.Contains(short, "没有命中也会成功") || !strings.Contains(short, "跳过空行") {
		t.Fatalf("长短帮助内容或输出通道有误：%d %d %q %q", code, status, diagnostic, errb)
	}
	example := `echo "connection refused" | logx --contains refused -`
	before, _, found := strings.Cut(help, "\n  "+example+"\n")
	if !found || strings.Count(before, "\n")+2 > 15 {
		t.Fatalf("前 15 行缺少首例 %s", example)
	}
	out, diagnostic, code := runCLI("--bad-option")
	if code != 2 || out != "" || !strings.Contains(diagnostic, "未知选项 --bad-option") || strings.Contains(diagnostic, "unknown flag") {
		t.Fatalf("%d %q %q", code, out, diagnostic)
	}
}

func TestShortHelpPipelinesAndBoundaries(t *testing.T) {
	for _, args := range [][]string{{"-h"}, {"--no-color", "-h"}, {"-h", "--no-color"}} {
		out, err, code := runCLI(args...)
		if code != 0 || err != "" || out != shortHelp || strings.ContainsAny(out, "\x1b\t") {
			t.Fatalf("%q: %d %q %q", args, code, out, err)
		}
	}
	for _, tc := range []struct{ args, want string }{
		{"--contains refused -", "-\t-\tconnection refused\n"},
		{"--stats -q -", "1\n"},
	} {
		out, err, code := runCLIStdin(bytes.NewReader([]byte("connection refused\n")), strings.Fields(tc.args)...)
		if code != 0 || err != "" || out != tc.want || !strings.Contains(shortHelp, `echo "connection refused" | logx `+tc.args+"\n") {
			t.Fatalf("%s: %d %q %q", tc.args, code, out, err)
		}
	}
	out, _, code := runCLI("--", "-h")
	if code == 0 || out == shortHelp {
		t.Fatal("-- 后的路径被当作帮助")
	}
	out, _, code = runCLI("-h", "--help")
	if code != 0 || !strings.Contains(out, "--ratio-field") {
		t.Fatal("显式完整帮助应优先")
	}
}
