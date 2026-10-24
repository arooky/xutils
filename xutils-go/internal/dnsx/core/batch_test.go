package core

import (
	"bytes"
	"errors"
	"io"
	"strings"
	"testing"
)

func TestReadNamesBOMCRLFNoTrailingNewlineAndDuplicates(t *testing.T) {
	in := "\uFEFFlocalhost\r\n\r\n  \nlocalhost"
	got, errObj := ReadNames(strings.NewReader(in))
	if errObj != nil {
		t.Fatalf("err=%v", errObj)
	}
	want := []string{"localhost", "localhost"}
	if strings.Join(got, ",") != strings.Join(want, ",") {
		t.Fatalf("got=%v", got)
	}
}

func TestReadNamesTrimsUnicodeSpaceEdges(t *testing.T) {
	got, errObj := ReadNames(strings.NewReader("ok.test\v\nok.test\f\n\u00a0ok.test\u00a0\n"))
	if errObj != nil {
		t.Fatalf("err=%v", errObj)
	}
	if strings.Join(got, ",") != "ok.test,ok.test,ok.test" {
		t.Fatalf("got=%v", got)
	}
}

func TestReadNamesEmpty(t *testing.T) {
	for _, in := range []string{"", "\n\n", "  \r\n", "\uFEFF\n"} {
		got, errObj := ReadNames(strings.NewReader(in))
		if got != nil || errObj == nil || errObj.Code != CodeInvalidInput {
			t.Fatalf("in=%q got=%v err=%v", in, got, errObj)
		}
		if !strings.Contains(errObj.Message, "没有有效主机名") {
			t.Fatalf("message=%q", errObj.Message)
		}
	}
}

func TestReadNamesFirstBadLine(t *testing.T) {
	cases := []struct {
		in   string
		line string
		frag string
	}{
		{"ok.test\nfoo bar\nalso.test", "2", "空白"},
		{"ok.test\nbad\u00a0name", "2", "空白"},
		{"ok.test\nbad\vname", "2", "空白"},
		{"ok.test\nbad\fname", "2", "空白"},
		{"ok.test\n-\n", "2", `"-"`},
		{"ok.test\nlo\x00cal\n", "2", "NUL"},
		{"ok.test\n\xff\n", "2", "UTF-8"},
		{"\n\nok.test\nhttp://bad.test", "4", "URL"},
	}
	for _, c := range cases {
		got, errObj := ReadNames(strings.NewReader(c.in))
		if got != nil {
			t.Fatalf("坏行不得返回前缀 in=%q got=%v", c.in, got)
		}
		if errObj == nil || errObj.Code != CodeInvalidInput {
			t.Fatalf("in=%q err=%v", c.in, errObj)
		}
		if !strings.Contains(errObj.Message, "第 "+c.line+" 行") || !strings.Contains(errObj.Message, c.frag) {
			t.Fatalf("message=%q", errObj.Message)
		}
	}
}

func TestReadNamesIOErrorDiscardsPrefix(t *testing.T) {
	r := &scriptedReader{ops: []readOp{
		{data: "localhost\n", err: nil},
		{data: "", err: errors.New("stdin exploded")},
	}}
	got, errObj := ReadNames(r)
	if got != nil || errObj == nil || errObj.Code != CodeIOError {
		t.Fatalf("got=%v err=%v", got, errObj)
	}
	if !strings.Contains(errObj.Message, "stdin exploded") {
		t.Fatalf("message=%q", errObj.Message)
	}
}

func TestReadNamesImmediateIOError(t *testing.T) {
	_, errObj := ReadNames(errReader{errors.New("closed")})
	if errObj == nil || errObj.Code != CodeIOError {
		t.Fatalf("err=%v", errObj)
	}
}

func TestMergeQueryExitPriority(t *testing.T) {
	if MergeQueryExit(ExitOK, ExitNotFound) != ExitNotFound {
		t.Fatal("4 盖过 0")
	}
	if MergeQueryExit(ExitNotFound, ExitNo) != ExitNo {
		t.Fatal("1 盖过 4")
	}
	if MergeQueryExit(ExitNo, ExitTimeout) != ExitTimeout {
		t.Fatal("124 盖过 1")
	}
	if MergeQueryExit(ExitTimeout, ExitNo) != ExitTimeout {
		t.Fatal("已有 124 不被 1 降级")
	}
	if MergeQueryExit(ExitNotFound, ExitOK) != ExitNotFound {
		t.Fatal("0 不盖过 4")
	}
	if MergeQueryExit(ExitOK, ExitOK) != ExitOK {
		t.Fatal("全成功仍为 0")
	}
}

type readOp struct {
	data string
	err  error
}

type scriptedReader struct {
	ops []readOp
	i   int
}

func (s *scriptedReader) Read(p []byte) (int, error) {
	if s.i >= len(s.ops) {
		return 0, io.EOF
	}
	op := s.ops[s.i]
	s.i++
	n := copy(p, op.data)
	return n, op.err
}

type errReader struct{ err error }

func (e errReader) Read(p []byte) (int, error) {
	return 0, e.err
}

func TestReadNamesTooLong(t *testing.T) {
	line := bytes.Repeat([]byte("a"), maxNameLine+1)
	_, errObj := ReadNames(bytes.NewReader(append(line, '\n')))
	if errObj == nil || errObj.Code != CodeIOError || !strings.Contains(errObj.Message, "1 MiB") {
		t.Fatalf("err=%v", errObj)
	}
}
