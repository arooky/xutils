package cli

import (
	"fmt"
	"strings"
	"testing"
	"time"
)

func TestDailyHelpAndUnknownOption(t *testing.T) {
	help, diagnostic, code := runCLI("--help")
	short, errb, status := runCLI("-h")
	if code != 0 || status != 0 || diagnostic != "" || errb != "" || help != short {
		t.Fatalf("长短帮助不一致：%d %d %q %q", code, status, diagnostic, errb)
	}
	example := `recentx --top 5 .`
	before, _, found := strings.Cut(help, "\n  "+example+"\n")
	if !found || strings.Count(before, "\n")+2 > 15 {
		t.Fatalf("前 15 行缺少首例 %s", example)
	}
	if strings.Contains(help, "samples/fixtures") || !strings.Contains(help, "UTC") ||
		!strings.Contains(help, "本地时间") || !strings.Contains(help, "010 为 8，08 无效") {
		t.Fatal("练习目录、时区或数量的说明缺失")
	}
	out, diagnostic, code := runCLI("--bad-option")
	if code != 2 || out != "" || !strings.Contains(diagnostic, "未知选项 --bad-option") || strings.Contains(diagnostic, "unknown flag") {
		t.Fatalf("%d %q %q", code, out, diagnostic)
	}
}

func TestDailyRankingAndLegacyNumbers(t *testing.T) {
	t.Chdir(t.TempDir())
	stamp := time.Date(2026, 6, 2, 5, 30, 0, 0, time.UTC)
	var names []string
	for i := 1; i <= 12; i++ {
		names = append(names, fmt.Sprintf("log%02d.txt", i))
	}
	for i := len(names) - 1; i >= 0; i-- {
		writeAged(t, names[i], stamp)
	}
	first, errb, code := runCLI("--top", "5", ".")
	legacy, _, oldCode := runCLI("--type", "file", "--top", "5", ".")
	if code != 0 || errb != "" || oldCode != 0 || first != legacy {
		t.Fatalf("省略 --type file 后首例结果不一致：%q、%q", first, legacy)
	}
	prefix := stamp.Format(time.RFC3339) + "\t"
	if first != prefix+strings.Join(names[:5], "\n"+prefix)+"\n" {
		t.Fatalf("首例应以 UTC 显示，同一时刻按路径取前五名：%q", first)
	}
	for value, count := range map[string]int{"8": 8, "010": 8, "10": 10, "0xA": 10, "": 12} {
		args := []string{"-q", "."}
		if value != "" {
			args = append([]string{"--top", value}, args...)
		}
		got, _, exit := runCLI(args...)
		if exit != 0 || got != strings.Join(names[:count], "\n")+"\n" {
			t.Errorf("top=%q 数量或顺序不符：%q", value, got)
		}
	}
	if out, diag, exit := runCLI("--top", "08", "."); exit != 3 || out != "" || !strings.Contains(diag, "用 8 代替 08") {
		t.Fatalf("前导零错误缺少修正建议：%d %q %q", exit, out, diag)
	}
}
