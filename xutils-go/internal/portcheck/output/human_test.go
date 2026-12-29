package output

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/portcheck/core"
)

func TestFormatResult(t *testing.T) {
	t.Parallel()
	open := &core.CheckReport{Target: "127.0.0.1:80", Reachable: true, Status: core.StatusOpen, ElapsedMs: 1.2, LastMessage: "connected"}
	if got := FormatResult(open, false); !strings.HasPrefix(got, "127.0.0.1:80  open  ") {
		t.Fatalf("open=%q", got)
	}
	if got := FormatResult(open, true); got != "open" {
		t.Fatalf("quiet open=%q", got)
	}
	refused := &core.CheckReport{Target: "127.0.0.1:1", Reachable: false, Status: core.StatusRefused, ElapsedMs: 5, LastMessage: "connection refused"}
	got := FormatResult(refused, false)
	if !strings.Contains(got, "refused") || !strings.Contains(got, "connection refused") {
		t.Fatalf("refused=%q", got)
	}
	if got := FormatResult(refused, true); got != "refused" {
		t.Fatalf("quiet refused=%q", got)
	}
}

func TestFormatBatchResult(t *testing.T) {
	t.Parallel()
	targets := []core.Target{{Host: "127.0.0.1", Port: 80}, {Host: "::1", Port: 1}, {Host: "例子.测试", Port: 443}}
	w := TargetWidth(targets)
	if w != len("127.0.0.1:80") {
		t.Fatalf("width=%d", w)
	}
	open := &core.CheckReport{Target: "[::1]:1", Reachable: true, Status: core.StatusOpen, ElapsedMs: 1.23}
	if got := FormatBatchResult(open, w, false); got != "[::1]:1       open            1.2ms" {
		t.Fatalf("open=%q", got)
	}
	timedOut := &core.CheckReport{Target: "例子.测试:443", ElapsedMs: 2, Status: core.StatusTimeout, LastMessage: "timeout"}
	if got := FormatBatchResult(timedOut, w, false); got != "例子.测试:443     timeout         2ms  timeout" {
		t.Fatalf("timedOut=%q（按码点补齐）", got)
	}
	if got := FormatBatchResult(timedOut, w, true); got != "timeout" {
		t.Fatalf("quiet=%q", got)
	}
	if FormatBatchResult(nil, w, false) != "" {
		t.Fatal("nil 应为空")
	}
}

func TestColorizeNoColorPreservesText(t *testing.T) {
	t.Parallel()
	s := FormatError("x")
	if Colorize(s, KindFatal, false) != s {
		t.Fatal("无色时不得改写文本")
	}
	if Colorize(s, KindFatal, true) == s {
		t.Fatal("有色时应包裹 ANSI")
	}
}

func TestFormatDial(t *testing.T) {
	t.Parallel()
	if got := FormatDial("", "127.0.0.1:1"); got != "portcheck: dial tcp 127.0.0.1:1" {
		t.Fatalf("缺省=%q", got)
	}
	if got := FormatDial("tcp4", "127.0.0.1:1"); got != "portcheck: dial tcp4 127.0.0.1:1" {
		t.Fatalf("tcp4=%q", got)
	}
	if got := FormatDial("tcp6", "[::1]:1"); got != "portcheck: dial tcp6 [::1]:1" {
		t.Fatalf("tcp6=%q", got)
	}
	if got := FormatDial("udp", "127.0.0.1:1"); got != "portcheck: dial udp 127.0.0.1:1" {
		t.Fatalf("udp=%q", got)
	}
	if got := FormatDial("udp4", "127.0.0.1:1"); got != "portcheck: dial udp4 127.0.0.1:1" {
		t.Fatalf("udp4=%q", got)
	}
}
