package core

import (
	"strings"
	"testing"
)

func TestEncodeChineseSpace(t *testing.T) {
	out := Encode("中文 文件.txt")
	if out.ExitCode != ExitOK || out.Codec == nil || out.Command != CommandEncode {
		t.Fatalf("outcome=%+v", out)
	}
	want := "%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt"
	if out.Codec.Output != want {
		t.Fatalf("output=%q want %q", out.Codec.Output, want)
	}
	if out.Codec.Input != "中文 文件.txt" {
		t.Fatalf("input=%q", out.Codec.Input)
	}
	if strings.Contains(out.Codec.Output, "+") {
		t.Fatal("空格不得编成 +")
	}
}

func TestEncodeSlashAndKeepDot(t *testing.T) {
	out := Encode("a/b.txt")
	if out.ExitCode != ExitOK || out.Codec.Output != "a%2Fb.txt" {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestEncodeDoubleEncodesPercent(t *testing.T) {
	out := Encode("%20")
	if out.ExitCode != ExitOK || out.Codec.Output != "%2520" {
		t.Fatalf("二次编码：%+v", out)
	}
}

func TestEncodePreservesLeadingSpace(t *testing.T) {
	out := Encode("  hi")
	if out.ExitCode != ExitOK || out.Codec.Output != "%20%20hi" {
		t.Fatalf("不得 TrimSpace：%+v", out)
	}
}

func TestEncodeEmpty(t *testing.T) {
	out := Encode("")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestDecodeChinese(t *testing.T) {
	out := Decode("%E4%B8%AD%E6%96%87")
	if out.ExitCode != ExitOK || out.Codec == nil || out.Command != CommandDecode {
		t.Fatalf("outcome=%+v", out)
	}
	if out.Codec.Output != "中文" {
		t.Fatalf("output=%q", out.Codec.Output)
	}
}

func TestDecodePlusIsNotSpace(t *testing.T) {
	out := Decode("a+b")
	if out.ExitCode != ExitOK || out.Codec.Output != "a+b" {
		t.Fatalf("+ 不当空格：%+v", out)
	}
}

func TestDecodeRoundTrip(t *testing.T) {
	raw := "中文 文件.txt"
	enc := Encode(raw)
	dec := Decode(enc.Codec.Output)
	if dec.ExitCode != ExitOK || dec.Codec.Output != raw {
		t.Fatalf("roundtrip enc=%+v dec=%+v", enc, dec)
	}
}

func TestDecodeBadPercent(t *testing.T) {
	for _, in := range []string{"%ZZ", "%E", "%"} {
		out := Decode(in)
		if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
			t.Errorf("%q → %+v", in, out)
		}
	}
}

func TestDecodeNUL(t *testing.T) {
	out := Decode("%00")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("NUL 应拒绝：%+v", out)
	}
	if !strings.Contains(out.Err.Message, "NUL") {
		t.Errorf("message=%q", out.Err.Message)
	}
}

func TestDecodeDiagnosticRedactsPassword(t *testing.T) {
	out := Decode("https://user:s3cret@example.com/%ZZ")
	if out.ExitCode != ExitInvalidInput || out.Err == nil {
		t.Fatalf("outcome=%+v", out)
	}
	if strings.Contains(out.Err.Message, "s3cret") || !strings.Contains(out.Err.Message, "user:***@") {
		t.Fatalf("message=%q", out.Err.Message)
	}
}

func TestDecodeEmpty(t *testing.T) {
	out := Decode("")
	if out.ExitCode != ExitInvalidInput || out.Err == nil || out.Err.Code != CodeInvalidInput {
		t.Fatalf("outcome=%+v", out)
	}
}

func TestDecodeIdentityPlain(t *testing.T) {
	out := Decode("hello")
	if out.ExitCode != ExitOK || out.Codec.Output != "hello" {
		t.Fatalf("outcome=%+v", out)
	}
}
