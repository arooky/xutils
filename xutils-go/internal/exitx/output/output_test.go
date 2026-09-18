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
	if !strings.Contains(human, "未收录的常见码") {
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
