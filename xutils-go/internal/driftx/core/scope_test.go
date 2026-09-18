package core

import "testing"

func TestParseScopeDefaultAll(t *testing.T) {
	s, err := ParseScopeTokens(nil)
	if err != nil || s != AllScope() {
		t.Fatalf("nil → 全开：%+v %v", s, err)
	}
	s, err = ParseScopeTokens([]string{})
	if err != nil || s != AllScope() {
		t.Fatalf("empty → 全开：%+v %v", s, err)
	}
}

func TestParseScopeRepeatAndComma(t *testing.T) {
	s, err := ParseScopeTokens([]string{"path", "tools, env"})
	if err != nil {
		t.Fatal(err)
	}
	if !s.Path || !s.Tools || !s.Env {
		t.Fatalf("混用应全开：%+v", s)
	}
	if got := s.Names(); len(got) != 3 || got[0] != ScopePath || got[1] != ScopeTools || got[2] != ScopeEnv {
		t.Fatalf("规范序：%v", got)
	}

	s, err = ParseScopeTokens([]string{"env", "path", "path"})
	if err != nil || !s.Path || s.Tools || !s.Env {
		t.Fatalf("并集去重：%+v %v", s, err)
	}
	if got := s.Names(); len(got) != 2 || got[0] != "path" || got[1] != "env" {
		t.Fatalf("规范序忽略输入顺序：%v", got)
	}
}

func TestParseScopeUnknownAndEmpty(t *testing.T) {
	if _, err := ParseScopeTokens([]string{"dotnet"}); err == nil || err.Code != CodeUsageError {
		t.Fatal("dotnet 应 usage_error")
	}
	if _, err := ParseScopeTokens([]string{"PATH"}); err == nil || err.Code != CodeUsageError {
		t.Fatal("PATH 大小写应 usage_error")
	}
	if _, err := ParseScopeTokens([]string{","}); err == nil || err.Code != CodeUsageError {
		t.Fatal("空 token 应 usage_error")
	}
	if _, err := ParseScopeTokens([]string{"  "}); err == nil || err.Code != CodeUsageError {
		t.Fatal("空白应 usage_error")
	}
}
