package core

import "testing"

func TestSetOverwritesExistingQuery(t *testing.T) {
	out := Set("https://example.com/search?q=old", []string{"q=xutils"})
	if out.ExitCode != ExitOK || out.Set == nil || out.Command != CommandSet {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Set.Input != "https://example.com/search?q=old" {
		t.Fatalf("input=%q", out.Set.Input)
	}
	if len(out.Set.Set) != 1 || out.Set.Set[0].Key != "q" || out.Set.Set[0].Value != "xutils" {
		t.Fatalf("set=%+v", out.Set.Set)
	}
	if out.Set.Href != "https://example.com/search?q=xutils" {
		t.Fatalf("href=%q", out.Set.Href)
	}
}

func TestSetAppendsNewKey(t *testing.T) {
	out := Set("https://example.com/search?q=old", []string{"page=2"})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Set.Href != "https://example.com/search?q=old&page=2" {
		t.Fatalf("href=%q", out.Set.Href)
	}
}

func TestSetLastWriteWinsOnCLI(t *testing.T) {
	out := Set("https://example.com/", []string{"a=1", "b=2", "a=3"})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if len(out.Set.Set) != 2 {
		t.Fatalf("折叠后应 2 项：%+v", out.Set.Set)
	}
	if out.Set.Set[0] != (QueryPair{Key: "a", Value: "3"}) || out.Set.Set[1] != (QueryPair{Key: "b", Value: "2"}) {
		t.Fatalf("首次出现键序：%+v", out.Set.Set)
	}
	if out.Set.Href != "https://example.com/?a=3&b=2" {
		t.Fatalf("href=%q", out.Set.Href)
	}
}

func TestSetReplacesDuplicateKeysAtFirstPosition(t *testing.T) {
	out := Set("https://example.com/?a=1&b=2&a=3", []string{"a=9"})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Set.Href != "https://example.com/?a=9&b=2" {
		t.Fatalf("重复键只留首次位置：href=%q", out.Set.Href)
	}
}

func TestSetEmptyValue(t *testing.T) {
	out := Set("https://example.com/search?q=old", []string{"q="})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Set.Set[0].Value != "" {
		t.Fatalf("空 value：%+v", out.Set.Set)
	}
	if out.Set.Href != "https://example.com/search?q=" {
		t.Fatalf("href=%q", out.Set.Href)
	}
}

func TestSetPreservesFragment(t *testing.T) {
	out := Set("https://example.com/search?q=old#top", []string{"q=xutils"})
	if out.ExitCode != ExitOK || out.Set.Href != "https://example.com/search?q=xutils#top" {
		t.Fatalf("应保留 fragment：%+v", out.Set)
	}
}

func TestSetPathEscapeSpace(t *testing.T) {
	out := Set("https://example.com/search", []string{"q=a b"})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Set.Href != "https://example.com/search?q=a%20b" {
		t.Fatalf("空格应 PathEscape 为 %%20：href=%q", out.Set.Href)
	}
}

func TestSetTrimsURL(t *testing.T) {
	out := Set("  https://example.com/search?q=old  ", []string{"q=xutils"})
	if out.ExitCode != ExitOK || out.Set.Input != "https://example.com/search?q=old" {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetInvalidURL(t *testing.T) {
	out := Set("http://[", []string{"q=1"})
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetWhitespaceRejected(t *testing.T) {
	out := Set("http://ex ample.com/", []string{"q=1"})
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetMissingPair(t *testing.T) {
	out := Set("https://example.com/", nil)
	if out.ExitCode != ExitUsage || out.Err == nil || out.Err.Code != CodeUsageError {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetTokenWithoutEquals(t *testing.T) {
	out := Set("https://example.com/", []string{"novalue"})
	if out.ExitCode != ExitUsage || out.Err == nil || out.Err.Code != CodeUsageError {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetEmptyKey(t *testing.T) {
	out := Set("https://example.com/", []string{"=1"})
	if out.ExitCode != ExitUsage || out.Err == nil || out.Err.Code != CodeUsageError {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestSetDoubleEncodesPercent(t *testing.T) {
	out := Set("https://example.com/", []string{"q=a%20b"})
	if out.ExitCode != ExitOK {
		t.Fatalf("exit=%d err=%v", out.ExitCode, out.Err)
	}
	if out.Set.Href != "https://example.com/?q=a%2520b" {
		t.Fatalf("已编码值应二次编码：href=%q", out.Set.Href)
	}
}

func TestSetChineseHostToALabel(t *testing.T) {
	out := Set("https://例子.com/search?q=old", []string{"q=xutils"})
	if out.ExitCode != ExitOK || out.Set == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Set.Href != "https://xn--fsqu00a.com/search?q=xutils" {
		t.Fatalf("href=%q", out.Set.Href)
	}
	if derefHostUnicode(out.Set.HostUnicode) != "例子.com" {
		t.Fatalf("host_unicode=%q", derefHostUnicode(out.Set.HostUnicode))
	}
}
