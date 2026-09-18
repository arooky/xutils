package core

import (
	"math"
	"testing"
)

func TestParseDecimalAndHex(t *testing.T) {
	cases := []struct {
		in   string
		bits uint32
	}{
		{"0", 0},
		{"127", 127},
		{"0127", 127}, // 不当八进制
		{"+5", 5},
		{"0xC0000005", 0xC0000005},
		{"0xc0000005", 0xC0000005},
		{"0XC0000005", 0xC0000005},
		{"3221225477", 0xC0000005},
		{"-1073741819", 0xC0000005},
		{"  0x7F  ", 0x7F},
		{"9009", 9009},
		{"0x0", 0},
		{"4294967295", math.MaxUint32},
		{"0xFFFFFFFF", math.MaxUint32},
		{"-1", 0xFFFFFFFF},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			bits, input, errObj := Parse(c.in)
			if errObj != nil {
				t.Fatalf("Parse(%q) 失败：%v", c.in, errObj)
			}
			if bits != c.bits {
				t.Fatalf("bits=%#x 期望 %#x input=%q", bits, c.bits, input)
			}
		})
	}
}

func TestParseInvalid(t *testing.T) {
	bads := []string{
		"foo",
		"0x",
		"0xG",
		"C0000005",
		"0x100000000",
		"4294967296",
		"-2147483649",
		"1.5",
		"0b101",
		"-",
		"+",
		"十二",
	}
	for _, in := range bads {
		t.Run(in, func(t *testing.T) {
			_, _, errObj := Parse(in)
			if errObj == nil || errObj.Code != CodeInvalidInput {
				t.Fatalf("Parse(%q) 应 invalid_input，得到 %#v", in, errObj)
			}
		})
	}
	_, _, errObj := Parse("   ")
	if errObj == nil || errObj.Code != CodeInvalidInput {
		t.Fatalf("空白应 invalid_input，得到 %#v", errObj)
	}
}

func TestFormatHex(t *testing.T) {
	if got := FormatHex(0); got != "0x0" {
		t.Fatalf("got %s", got)
	}
	if got := FormatHex(127); got != "0x7F" {
		t.Fatalf("got %s", got)
	}
	if got := FormatHex(0xC0000005); got != "0xC0000005" {
		t.Fatalf("got %s", got)
	}
}

func TestParseLastDecimal(t *testing.T) {
	cases := []struct {
		in   string
		bits uint32
	}{
		{"1", 1},
		{"0", 0},
		{"127", 127},
		{"0127", 127},
		{"+5", 5},
		{"-1", 0xFFFFFFFF},
		{"  1  ", 1},
		{"4294967295", math.MaxUint32},
		{"-1073741819", 0xC0000005},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			bits, input, errObj := ParseLast(c.in, true)
			if errObj != nil {
				t.Fatalf("ParseLast(%q) 失败：%v", c.in, errObj)
			}
			if bits != c.bits {
				t.Fatalf("bits=%#x 期望 %#x input=%q", bits, c.bits, input)
			}
		})
	}
}

func TestParseLastNoLast(t *testing.T) {
	_, _, errObj := ParseLast("", false)
	if errObj == nil || errObj.Code != CodeNoLast {
		t.Fatalf("未设置应 no_last，得到 %#v", errObj)
	}

	bads := []string{"", "   ", "foo", "0xC0000005", "0X1", "1.5", "4294967296", "-2147483649", "0b101"}
	for _, in := range bads {
		t.Run(in, func(t *testing.T) {
			_, _, errObj := ParseLast(in, true)
			if errObj == nil || errObj.Code != CodeNoLast {
				t.Fatalf("ParseLast(%q) 应 no_last，得到 %#v", in, errObj)
			}
		})
	}
}
