package cli

import (
	"strings"
	"testing"
)

func TestDailyHelpAndUnknownOption(t *testing.T) {
	help, diagnostic, code := runCLI("--help")
	short, errb, status := runCLI("-h")
	if code != 0 || status != 0 || diagnostic != "" || errb != "" || help != short {
		t.Fatalf("长短帮助不一致：%d %d %q %q", code, status, diagnostic, errb)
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
