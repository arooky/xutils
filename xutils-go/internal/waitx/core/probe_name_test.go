package core

import (
	"runtime"
	"testing"
)

func TestNameMatchesWindows(t *testing.T) {
	t.Parallel()
	cases := []struct {
		name, query string
		want        bool
	}{
		{"explorer.exe", "explorer", true},
		{"explorer.exe", "explorer.exe", true},
		{"EXPLORER.EXE", "Explorer", true},
		{"notepad.exe", "NOTEPAD", true},
		{"cli.test.exe", "cli.test", true},
		{"waitx.exe", "waitx.EXE", true},
		{"a.exe.bak", "a.exe", false},
		{"explorer.exe", "explorer.exe.bak", false},
		{"svchost.exe", "host", false},
	}
	for _, c := range cases {
		if got := NameMatches(c.name, c.query, true); got != c.want {
			t.Errorf("Windows NameMatches(%q,%q)=%v 期望 %v", c.name, c.query, got, c.want)
		}
	}
}

func TestNameMatchesLinux(t *testing.T) {
	t.Parallel()
	cases := []struct {
		name, query string
		want        bool
	}{
		{"bash", "bash", true},
		{"Bash", "bash", false},
		{"bash", "BASH", false},
		{"explorer.exe", "explorer", false},
		{"nginx", "nginx", true},
		{"very-long-proce", "very-long-process-name", false},
	}
	for _, c := range cases {
		if got := NameMatches(c.name, c.query, false); got != c.want {
			t.Errorf("Linux NameMatches(%q,%q)=%v 期望 %v", c.name, c.query, got, c.want)
		}
	}
}

func TestParseNameTarget(t *testing.T) {
	t.Parallel()
	got, err := ParseNameTarget("explorer.exe")
	if err != nil || got != "explorer.exe" {
		t.Fatalf("got %q %v", got, err)
	}
	got, err = ParseNameTarget("  waitx  ")
	want := "waitx"
	if runtime.GOOS == "linux" {
		want = "  waitx  "
	}
	if err != nil || got != want {
		t.Fatalf("进程名 got %q %v，期望 %q", got, err, want)
	}
	if _, e := ParseNameTarget(""); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空名应 invalid_input：%v", e)
	}
	if _, e := ParseNameTarget("   "); e == nil || e.Code != CodeInvalidInput {
		t.Fatalf("空白名应 invalid_input：%v", e)
	}
}
