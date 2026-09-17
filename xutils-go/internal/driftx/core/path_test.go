package core

import "testing"

func TestSplitPathListWindows(t *testing.T) {
	got := SplitPathList(`C:\Windows; ;D:\Tools;`, ';')
	want := []string{`C:\Windows`, `D:\Tools`}
	if len(got) != len(want) || got[0] != want[0] || got[1] != want[1] {
		t.Fatalf("got %#v want %#v", got, want)
	}
}

func TestSplitPathListUnix(t *testing.T) {
	got := SplitPathList("/usr/bin::/opt/bin:", ':')
	want := []string{"/usr/bin", "/opt/bin"}
	if len(got) != 2 || got[0] != want[0] || got[1] != want[1] {
		t.Fatalf("got %#v", got)
	}
}

func TestSplitPathListEmpty(t *testing.T) {
	got := SplitPathList("", ';')
	if got == nil || len(got) != 0 {
		t.Fatalf("empty PATH 应为 [] 而非 nil：%#v", got)
	}
}

func TestNormalizeWindowsSlashAndCase(t *testing.T) {
	a := NormalizePathEntry(`C:/Windows/System32/`, true)
	b := NormalizePathEntry(`c:\windows\system32`, true)
	if a != b {
		t.Fatalf("%q vs %q", a, b)
	}
}

func TestNormalizeKeepsDriveRoot(t *testing.T) {
	root := NormalizePathEntry(`C:\`, true)
	drive := NormalizePathEntry(`C:`, true)
	if root == drive {
		t.Fatal(`C:\ 与 C: 必须保持区别`)
	}
}

func TestNormalizeUnixCaseSensitive(t *testing.T) {
	if NormalizePathEntry("/Usr/bin", false) == NormalizePathEntry("/usr/bin", false) {
		t.Fatal("Unix 不应忽略大小写")
	}
	if NormalizePathEntry("/usr/bin/", false) != "/usr/bin" {
		t.Fatal("Unix 应去掉尾部 /")
	}
}
