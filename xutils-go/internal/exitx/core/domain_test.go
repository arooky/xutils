package core

import "testing"

func TestParseDomainTokensDefaultAll(t *testing.T) {
	got, err := ParseDomainTokens(nil)
	if err != nil || got != nil {
		t.Fatalf("nil → %+v %v", got, err)
	}
	got, err = ParseDomainTokens([]string{})
	if err != nil || got != nil {
		t.Fatalf("empty → %+v %v", got, err)
	}
}

func TestParseDomainTokensRepeatAndDedupe(t *testing.T) {
	got, err := ParseDomainTokens([]string{"posix", "win32"})
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 2 || got[0] != DomainPOSIX || got[1] != DomainWin32 {
		t.Fatalf("got=%v", got)
	}
	got, err = ParseDomainTokens([]string{"posix", "posix"})
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 1 || got[0] != DomainPOSIX {
		t.Fatalf("dedupe=%v", got)
	}
	got, err = ParseDomainTokens([]string{"errno"})
	if err != nil || len(got) != 1 || got[0] != DomainErrno {
		t.Fatalf("errno=%v %v", got, err)
	}
}

func TestParseDomainTokensInvalid(t *testing.T) {
	cases := []string{"foo", "POSIX", "sqlite", "hresult", "posix,win32", "  "}
	for _, tok := range cases {
		if _, err := ParseDomainTokens([]string{tok}); err == nil || err.Code != CodeInvalidInput {
			t.Errorf("%q 应 invalid_input，得到 %v", tok, err)
		}
	}
	if _, err := ParseDomainTokens([]string{""}); err == nil || err.Code != CodeInvalidInput {
		t.Errorf("空 token 应 invalid_input，得到 %v", err)
	}
}
