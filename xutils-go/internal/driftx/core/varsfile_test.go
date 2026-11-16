package core

import (
	"bytes"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

func TestParseVarsFileGrammar(t *testing.T) {
	cases := []struct {
		name string
		raw  []byte
		want []string
	}{
		{"empty", nil, nil},
		{"BOM only", []byte("\uFEFF"), nil},
		{"blank and whole line comments", []byte(" \t\r\n\n\r  # 合成注释 NAME=value\r\n# second\n"), nil},
		{"LF", []byte("HOME\nCustom\n_\nA0_b9\n"), []string{"HOME", "Custom", "_", "A0_b9"}},
		{"CRLF", []byte("HOME\r\nCustom\r\n"), []string{"HOME", "Custom"}},
		{"CR", []byte("HOME\rCustom\r"), []string{"HOME", "Custom"}},
		{"BOM mixed endings trim preserve duplicates", []byte("\uFEFF# comment\r\n \tHOME \t\n\rCustom\r\nHOME\nCustom\r_0\n"), []string{"HOME", "Custom", "HOME", "Custom", "_0"}},
		{"case identities", []byte("HOME\nhome\nCustom\ncustom\n"), []string{"HOME", "home", "Custom", "custom"}},
		{"Unicode outer whitespace", []byte("\u2003Custom\u00A0\n"), []string{"Custom"}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			before := bytes.Clone(tc.raw)
			got, e := ParseVarsFile(tc.raw)
			if e != nil || !slices.Equal(got, tc.want) {
				t.Fatalf("names=%q error=%v want=%q", got, e, tc.want)
			}
			if !bytes.Equal(tc.raw, before) {
				t.Fatal("parser mutated input bytes")
			}
		})
	}
}

func TestParseVarsFileRejectsInvalidNamesAndUTF8(t *testing.T) {
	cases := []struct {
		name string
		raw  []byte
	}{
		{"assignment", []byte("Custom=synthetic-only\n")},
		{"empty assignment", []byte("Custom=\n")},
		{"inline comment", []byte("Custom # comment\n")},
		{"inline hash", []byte("Custom#comment\n")},
		{"digit first", []byte("0CUSTOM\n")},
		{"dash first", []byte("-CUSTOM\n")},
		{"dot first", []byte(".CUSTOM\n")},
		{"plus first", []byte("+CUSTOM\n")},
		{"dash inside", []byte("CUSTOM-NAME\n")},
		{"dot inside", []byte("CUSTOM.NAME\n")},
		{"space inside", []byte("CUSTOM NAME\n")},
		{"tab inside", []byte("CUSTOM\tNAME\n")},
		{"NUL", []byte("CUSTOM\x00NAME\n")},
		{"Unicode first", []byte("变量\n")},
		{"Unicode suffix", []byte("CUSTOMé\n")},
		{"Unicode digit", []byte("CUSTOM１\n")},
		{"Unicode zero width", []byte("CUSTOM\u200b\n")},
		{"Unicode replacement", []byte("CUSTOM\uFFFD\n")},
		{"embedded BOM", []byte("Custom\n\uFEFFOther\n")},
		{"BOM in comment", []byte("# comment\uFEFF\nCustom\n")},
		{"BOM in later comment", []byte("Custom\n# \uFEFFcomment\n")},
		{"double BOM", []byte("\uFEFF\uFEFFCustom\n")},
		{"invalid UTF8", []byte{0xff, 0xfe}},
		{"truncated UTF8", []byte{'C', 0xe4, 0xb8}},
		{"overlong UTF8", []byte{'#', 0xc0, 0xaf}},
		{"UTF8 surrogate in comment", []byte{'#', 0xed, 0xa0, 0x80}},
		{"invalid UTF8 after BOM", []byte{0xef, 0xbb, 0xbf, '#', 0xff}},
		{"UTF16 BOM", []byte{0xff, 0xfe, 'C', 0}},
		{"invalid after valid line", []byte("Custom\n0Other\n")},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			_, e := ParseVarsFile(tc.raw)
			assertVarsInvalid(t, e)
		})
	}
}

func TestParseVarsFileRejectsAll16PATHCaseVariants(t *testing.T) {
	for mask := 0; mask < 16; mask++ {
		name := []byte("PATH")
		for i := range name {
			if mask&(1<<i) != 0 {
				name[i] += 'a' - 'A'
			}
		}
		t.Run(string(name), func(t *testing.T) {
			_, e := ParseVarsFile([]byte(" \t" + string(name) + " \r\n"))
			assertVarsInvalid(t, e)
		})
	}
}

func assertVarsInvalid(t *testing.T, e *Error) {
	t.Helper()
	if e == nil || e.Code != CodeInvalidPath || ExitCodeFor(e) != ExitInvalidInput {
		t.Fatalf("want invalid_path / 3, got %#v", e)
	}
}

func TestVarsFileValidLineLimitsBeforeDedup(t *testing.T) {
	for _, repeated := range []bool{false, true} {
		for _, count := range []int{4096, 4097} {
			t.Run(fmt.Sprintf("repeated=%t/lines=%d", repeated, count), func(t *testing.T) {
				var b strings.Builder
				for i := 0; i < count; i++ {
					b.WriteString("# ignored\n\n")
					if repeated {
						b.WriteString("Custom\n")
					} else {
						fmt.Fprintf(&b, "Custom_%d\n", i)
					}
				}
				raw := []byte(b.String())
				path := filepath.Join(t.TempDir(), "vars.txt")
				if err := os.WriteFile(path, raw, 0o600); err != nil {
					t.Fatal(err)
				}
				for _, parse := range []struct {
					name string
					fn   func() ([]string, *Error)
				}{
					{"parse", func() ([]string, *Error) { return ParseVarsFile(raw) }},
					{"read", func() ([]string, *Error) { return ReadVarsFile(path) }},
				} {
					t.Run(parse.name, func(t *testing.T) {
						got, e := parse.fn()
						if count == 4097 {
							assertVarsInvalid(t, e)
							return
						}
						if e != nil || len(got) != count {
							t.Fatalf("valid lines must be preserved before dedup: len=%d error=%v", len(got), e)
						}
						for i, name := range got {
							want := "Custom"
							if !repeated {
								want = fmt.Sprintf("Custom_%d", i)
							}
							if name != want {
								t.Fatalf("name[%d]=%q want=%q", i, name, want)
							}
						}
					})
				}
			})
		}
	}
}

func TestVarsFileByteLimitsIncludeBOMAndComments(t *testing.T) {
	const limit = 1 << 20
	for _, bom := range []string{"", "\uFEFF"} {
		for _, size := range []int{limit, limit + 1} {
			t.Run(fmt.Sprintf("BOM=%t/bytes=%d", bom != "", size), func(t *testing.T) {
				// 用大注释触达字节上限，不附加变量名长度限制。
				const tail = "\nCustom\n"
				raw := []byte(bom + "#" + strings.Repeat("x", size-len(bom)-1-len(tail)) + tail)
				if len(raw) != size {
					t.Fatalf("fixture bytes=%d", len(raw))
				}
				path := filepath.Join(t.TempDir(), "vars.txt")
				if err := os.WriteFile(path, raw, 0o600); err != nil {
					t.Fatal(err)
				}
				for _, fn := range []func() ([]string, *Error){
					func() ([]string, *Error) { return ParseVarsFile(raw) },
					func() ([]string, *Error) { return ReadVarsFile(path) },
				} {
					got, e := fn()
					if size > limit {
						assertVarsInvalid(t, e)
					} else if e != nil || !slices.Equal(got, []string{"Custom"}) {
						t.Fatalf("exactly 1MiB must succeed: names=%q error=%v", got, e)
					}
				}
			})
		}
	}
}

func TestReadVarsFilePathsAndContent(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "vars.txt")
	for _, raw := range [][]byte{nil, []byte("# only comment\r\n"), []byte("\uFEFFHOME\rCustom\r\nCustom\n")} {
		if err := os.WriteFile(path, raw, 0o600); err != nil {
			t.Fatal(err)
		}
		want, pe := ParseVarsFile(raw)
		got, e := ReadVarsFile(path)
		if pe != nil || e != nil || !slices.Equal(got, want) {
			t.Fatalf("read names=%q error=%v parse names=%q error=%v", got, e, want, pe)
		}
	}
	for _, invalid := range []string{"", " \t", "-", "nul\x00path"} {
		_, e := ReadVarsFile(invalid)
		assertVarsInvalid(t, e)
	}
	for _, tc := range []struct {
		path string
		code string
		exit int
	}{
		{filepath.Join(dir, "missing.txt"), CodeNotFound, ExitNotFound},
		{dir, CodeNotAFile, ExitInvalidInput},
	} {
		_, e := ReadVarsFile(tc.path)
		if e == nil || e.Code != tc.code || ExitCodeFor(e) != tc.exit {
			t.Fatalf("path=%q error=%#v want=%s/%d", tc.path, e, tc.code, tc.exit)
		}
	}
	if err := os.WriteFile(path, []byte("Custom=synthetic-only\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	_, e := ReadVarsFile(path)
	assertVarsInvalid(t, e)
}
