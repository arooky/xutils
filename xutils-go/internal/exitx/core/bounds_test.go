package core

import "testing"

// 期望值是手写字面量。不用 Parse / ValueOf / FormatHex 生成对照。
func TestParseBoundsBitPattern(t *testing.T) {
	cases := []struct {
		in       string
		input    string
		unsigned uint32
		signed   int32
		hex      string
	}{
		{"0", "0", 0, 0, "0x0"},
		{"42", "42", 42, 42, "0x2A"},
		{"0127", "0127", 127, 127, "0x7F"},
		{"+0", "+0", 0, 0, "0x0"},
		{"-0", "-0", 0, 0, "0x0"},
		{"2147483647", "2147483647", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"+2147483647", "+2147483647", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"2147483648", "2147483648", 2147483648, -2147483648, "0x80000000"},
		{"-2147483648", "-2147483648", 2147483648, -2147483648, "0x80000000"},
		{"4294967295", "4294967295", 4294967295, -1, "0xFFFFFFFF"},
		{"-1", "-1", 4294967295, -1, "0xFFFFFFFF"},
		{"0x7FFFFFFF", "0x7FFFFFFF", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"0x7fffffff", "0x7fffffff", 2147483647, 2147483647, "0x7FFFFFFF"},
		{"0x80000000", "0x80000000", 2147483648, -2147483648, "0x80000000"},
		{"0X80000000", "0X80000000", 2147483648, -2147483648, "0x80000000"},
		{"0xFFFFFFFF", "0xFFFFFFFF", 4294967295, -1, "0xFFFFFFFF"},
		{"0Xffffffff", "0Xffffffff", 4294967295, -1, "0xFFFFFFFF"},
		{"0x0000002A", "0x0000002A", 42, 42, "0x2A"},
		{"  42  ", "42", 42, 42, "0x2A"},
		{"\t-2147483648\t", "-2147483648", 2147483648, -2147483648, "0x80000000"},
	}
	for _, c := range cases {
		t.Run(c.in, func(t *testing.T) {
			bits, input, errObj := Parse(c.in)
			if errObj != nil {
				t.Fatalf("Parse 应成功，得到 %#v", errObj)
			}
			if input != c.input {
				t.Fatalf("input=%q 期望 %q", input, c.input)
			}
			if bits != c.unsigned {
				t.Fatalf("bits=%d 期望 %d", bits, c.unsigned)
			}
			v := ValueOf(bits)
			if v.Unsigned != c.unsigned || v.Signed != c.signed || v.Hex != c.hex {
				t.Fatalf("value unsigned=%d signed=%d hex=%s", v.Unsigned, v.Signed, v.Hex)
			}
			if uint32(v.Signed) != v.Unsigned {
				t.Fatalf("int32 视图与 uint32 位模式不一致 signed=%d unsigned=%d", v.Signed, v.Unsigned)
			}
		})
	}
}

func TestParseRejectsEmptyOverflowAndGarbage(t *testing.T) {
	bads := []string{
		"",
		"   ",
		"\t",
		"\n",
		"foo",
		"12a",
		"0x",
		"0X",
		"0xG",
		"0x100000000",
		"4294967296",
		"-2147483649",
		"1.5",
		"++1",
		"+-1",
		"1_000",
		"C0000005",
		"-0x1",
		"+",
		"-",
		"0b10",
		"0o10",
		"1\x00",
		"十二",
	}
	for _, in := range bads {
		t.Run(in, func(t *testing.T) {
			_, _, errObj := Parse(in)
			if errObj == nil {
				t.Fatalf("Parse(%q) 应失败", in)
			}
			if errObj.Code != CodeInvalidInput {
				t.Fatalf("code=%s 期望 invalid_input", errObj.Code)
			}
		})
	}
}

func TestExplainUnknownCodeIsSuccess(t *testing.T) {
	for _, in := range []string{"42", "256", "99999", "2147483647", "0x100", "4294967295"} {
		t.Run(in, func(t *testing.T) {
			o := Explain(in)
			if o.ExitCode != ExitOK {
				t.Fatalf("未收录的合法码应退出 0，得到 %d err=%v", o.ExitCode, o.Err)
			}
			if o.Err != nil || o.Report == nil {
				t.Fatalf("outcome=%+v", o)
			}
			if len(o.Report.Matches) != 0 {
				t.Fatalf("不应命中常见表：%+v", o.Report.Matches)
			}
		})
	}
}

func TestParseLastBoundsAndNotHex(t *testing.T) {
	ok := []struct {
		in       string
		input    string
		unsigned uint32
		signed   int32
	}{
		{"0", "0", 0, 0},
		{"42", "42", 42, 42},
		{"2147483647", "2147483647", 2147483647, 2147483647},
		{"-2147483648", "-2147483648", 2147483648, -2147483648},
		{"4294967295", "4294967295", 4294967295, -1},
		{"  7  ", "7", 7, 7},
	}
	for _, c := range ok {
		t.Run("ok_"+c.in, func(t *testing.T) {
			bits, input, errObj := ParseLast(c.in, true)
			if errObj != nil {
				t.Fatalf("应成功：%v", errObj)
			}
			if input != c.input || bits != c.unsigned {
				t.Fatalf("input=%q bits=%d", input, bits)
			}
			v := ValueOf(bits)
			if v.Signed != c.signed || uint32(v.Signed) != v.Unsigned {
				t.Fatalf("signed=%d unsigned=%d", v.Signed, v.Unsigned)
			}
		})
	}

	bads := []string{"", "   ", "foo", "0x10", "0X1", "1.5", "4294967296", "-2147483649", "++1", "十二"}
	for _, in := range bads {
		t.Run("bad_"+in, func(t *testing.T) {
			_, _, errObj := ParseLast(in, true)
			if errObj == nil || errObj.Code != CodeNoLast {
				t.Fatalf("LASTEXITCODE 非法应是 no_last，得到 %#v", errObj)
			}
		})
	}

	_, _, unset := ParseLast("1", false)
	if unset == nil || unset.Code != CodeNoLast {
		t.Fatalf("未设置应 no_last，得到 %#v", unset)
	}
}
