package cli

import (
	"strings"
	"testing"
)

func TestDailyHelpAndUnknownOption(t *testing.T) {
	help, diagnostic, code := runCLI(t, "--help")
	short, errb, status := runCLI(t, "-h")
	if code != 0 || status != 0 || diagnostic != "" || errb != "" || help != short {
		t.Fatalf("长短帮助不一致：%d %d %q %q", code, status, diagnostic, errb)
	}
	example := `sizex .`
	before, _, found := strings.Cut(help, "\n    "+example+"\n")
	if !found || strings.Count(before, "\n")+2 > 15 {
		t.Fatalf("前 15 行缺少首例 %s", example)
	}
	for _, note := range []string{"空项返回 3", "末项缺 NUL 仍会统计", "上游成功", "Windows", "UTF-8", "Unix 保留路径原字节"} {
		if !strings.Contains(help, note) {
			t.Errorf("--read0 帮助缺少 %q", note)
		}
	}
	out, diagnostic, code := runCLI(t, "--bad-option")
	if code != 2 || out != "" || !strings.Contains(diagnostic, "未知选项 --bad-option") || strings.Contains(diagnostic, "unknown flag") {
		t.Fatalf("%d %q %q", code, out, diagnostic)
	}
}
