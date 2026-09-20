package core

import "testing"

func TestJoinRelativePathAgainstHTTPS(t *testing.T) {
	out := Join("https://example.com/api/", "../users")
	if out.ExitCode != ExitOK || out.Join == nil || out.Command != CommandJoin {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Join.Base != "https://example.com/api/" || out.Join.Ref != "../users" {
		t.Fatalf("base/ref=%+v", out.Join)
	}
	if out.Join.Resolved != "https://example.com/users" {
		t.Fatalf("resolved=%q", out.Join.Resolved)
	}
}

func TestJoinAbsoluteRefIgnoresBase(t *testing.T) {
	out := Join("https://example.com/api/", "https://other.example/x")
	if out.ExitCode != ExitOK || out.Join.Resolved != "https://other.example/x" {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestJoinQueryAndFragment(t *testing.T) {
	out := Join("https://example.com/api?old=1", "items?page=2#top")
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Join.Resolved != "https://example.com/items?page=2#top" {
		t.Fatalf("resolved=%q", out.Join.Resolved)
	}
}

func TestJoinTrimsSpace(t *testing.T) {
	out := Join("  https://example.com/api/  ", "  ../users  ")
	if out.ExitCode != ExitOK || out.Join.Resolved != "https://example.com/users" {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Join.Base != "https://example.com/api/" || out.Join.Ref != "../users" {
		t.Fatalf("trim 后应写入报告：%+v", out.Join)
	}
}

func TestJoinRelativeBaseStaysRelative(t *testing.T) {
	out := Join("/api/", "../users")
	if out.ExitCode != ExitOK || out.Join.Resolved != "/users" {
		t.Fatalf("标准库允许相对 base：%+v", out)
	}
}

func TestJoinInvalidBase(t *testing.T) {
	out := Join("http://[", "../users")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Err.Message != "base: http://[: 无法解析为 URL/URI" {
		t.Fatalf("message=%q", out.Err.Message)
	}
}

func TestJoinInvalidRef(t *testing.T) {
	out := Join("https://example.com/", "http://[")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Err.Message != "ref: http://[: 无法解析为 URL/URI" {
		t.Fatalf("message=%q", out.Err.Message)
	}
}

func TestJoinWhitespaceRejected(t *testing.T) {
	out := Join("http://ex ample.com/", "a")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestJoinEmptyBase(t *testing.T) {
	out := Join("   ", "../users")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Err.Message != "base URL/URI 为空" {
		t.Fatalf("message=%q", out.Err.Message)
	}
}

func TestJoinEmptyRef(t *testing.T) {
	out := Join("https://example.com/", "")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Err.Message != "ref URL/URI 为空" {
		t.Fatalf("message=%q", out.Err.Message)
	}
}

func TestJoinChineseHostToALabel(t *testing.T) {
	out := Join("https://例子.com/api/", "../users")
	if out.ExitCode != ExitOK || out.Join == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Join.Resolved != "https://xn--fsqu00a.com/users" {
		t.Fatalf("resolved=%q", out.Join.Resolved)
	}
	if derefHostUnicode(out.Join.HostUnicode) != "例子.com" {
		t.Fatalf("host_unicode=%q", derefHostUnicode(out.Join.HostUnicode))
	}
}

func TestJoinASCIIHostUnicodeEqualsHost(t *testing.T) {
	out := Join("https://example.com/api/", "../users")
	if out.ExitCode != ExitOK || out.Join == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if derefHostUnicode(out.Join.HostUnicode) != "example.com" {
		t.Fatalf("host_unicode=%q", derefHostUnicode(out.Join.HostUnicode))
	}
}
