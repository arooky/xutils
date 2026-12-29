package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

func TestFormatResultQuietAndUnknown(t *testing.T) {
	r := core.Lookup("42", 42, nil)
	if got := FormatResult(r, true); got != "unknown" {
		t.Fatalf("quiet unknown=%q", got)
	}
	human := FormatResult(r, false)
	if !strings.Contains(human, "当前范围未收录") {
		t.Fatalf("human=%q", human)
	}
}

func TestFormatResult127(t *testing.T) {
	r := core.Lookup("127", 127, nil)
	q := FormatResult(r, true)
	if q != "command_not_found" {
		t.Fatalf("quiet=%q", q)
	}
	h := FormatResult(r, false)
	if !strings.Contains(h, "0x7F") || !strings.Contains(h, "command_not_found") || !strings.Contains(h, "POSIX/shell") {
		t.Fatalf("human=%q", h)
	}
}

func TestFormatResultRunHeader(t *testing.T) {
	o := core.ExplainRun([]string{"cmd", "/c", "exit", "1"}, 1, nil)
	h := FormatResult(o.Report, false)
	if strings.Contains(h, "cmd /c exit 1") || !strings.Contains(h, "退出码：1") || !strings.Contains(h, "general_error") {
		t.Fatalf("human=%q", h)
	}
	q := FormatResult(o.Report, true)
	if q != "general_error\nERROR_INVALID_FUNCTION" {
		t.Fatalf("quiet 仍只输出 name：%q", q)
	}
}

func TestMeaningFirst(t *testing.T) {
	h := FormatResult(core.Explain("124").Report, false)
	if !strings.HasPrefix(h, "124  timeout（POSIX/shell）  超时") || strings.Count(h, "124") != 1 {
		t.Fatalf("常见解释与来源应在首行：%q", h)
	}
	h = FormatResult(core.Explain("1").Report, false)
	if !strings.Contains(h, "general_error（POSIX/shell）") || !strings.Contains(h, "ERROR_INVALID_FUNCTION（Windows Win32）") {
		t.Fatalf("多义码应标明各自来源：%q", h)
	}
	h = FormatResult(core.Explain("-1073741819").Report, false)
	if !strings.Contains(h, "STATUS_ACCESS_VIOLATION（Windows NTSTATUS）") ||
		!strings.Contains(h, "0xC0000005  有符号 -1073741819  无符号 3221225477") {
		t.Fatalf("应保留两种不同的数值：%q", h)
	}
	for _, n := range []int{129, 130, 137, 139, 143, 159} {
		r := core.ExplainRun([]string{"tool", "sensitive-arg"}, n, nil).Report
		h = FormatResult(r, false)
		if strings.Contains(h, "sensitive-arg") || strings.Contains(h, "终止信号：") ||
			!strings.Contains(h, "仅凭数字无法确认") || r.Signal != nil {
			t.Fatalf("数值解释不能当成实际信号：%q", h)
		}
	}
}

func TestColorizeNoColorPreservesText(t *testing.T) {
	s := Colorize("exitx: 错误", KindFatal, false)
	if s != "exitx: 错误" {
		t.Fatalf("%q", s)
	}
	colored := Colorize("exitx: 错误", KindFatal, true)
	if !strings.Contains(colored, "exitx: 错误") || colored == "exitx: 错误" {
		t.Fatalf("应含 ANSI：%q", colored)
	}
}
