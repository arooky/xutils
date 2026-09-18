package core

import "testing"

func TestParseKindDefaultAll(t *testing.T) {
	k, err := ParseKindTokens(nil)
	if err != nil || !k.File || !k.Dir {
		t.Fatalf("缺省全开：%v %v", k, err)
	}
	k, err = ParseKindTokens([]string{})
	if err != nil || !k.File || !k.Dir {
		t.Fatalf("空切片全开：%v %v", k, err)
	}
}

func TestParseKindRepeatAndComma(t *testing.T) {
	k, err := ParseKindTokens([]string{"file", "dir, file"})
	if err != nil || !k.File || !k.Dir {
		t.Fatalf("混用并集：%v %v", k, err)
	}
	k, err = ParseKindTokens([]string{"file", "file"})
	if err != nil || !k.File || k.Dir {
		t.Fatalf("重复 file：%v %v", k, err)
	}
	k, err = ParseKindTokens([]string{"dir"})
	if err != nil || k.File || !k.Dir {
		t.Fatalf("仅 dir：%v %v", k, err)
	}
}

func TestParseKindUnknownAndEmpty(t *testing.T) {
	if _, err := ParseKindTokens([]string{"foo"}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("未知 token 应 usage_error：%v", err)
	}
	if _, err := ParseKindTokens([]string{"FILE"}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("大写 FILE 应 usage_error：%v", err)
	}
	if _, err := ParseKindTokens([]string{"files"}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("files 应 usage_error：%v", err)
	}
	if _, err := ParseKindTokens([]string{","}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("仅逗号应 usage_error：%v", err)
	}
	if _, err := ParseKindTokens([]string{"  "}); err == nil || err.Code != CodeUsageError {
		t.Fatalf("仅空白应 usage_error：%v", err)
	}
}
