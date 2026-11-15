package core

import (
	"errors"
	"io"
	"strings"
	"testing"
)

type errReader struct{ err error }

func (r errReader) Read([]byte) (int, error) { return 0, r.err }

func addrs(ts []Target) []string {
	out := make([]string, len(ts))
	for i, t := range ts {
		out[i] = t.Address()
	}
	return out
}

func TestReadTargetsAccepts(t *testing.T) {
	cases := []struct {
		name string
		in   string
		want []string
	}{
		{"lf", "127.0.0.1:80\nlocalhost:443\n", []string{"127.0.0.1:80", "localhost:443"}},
		{"crlf no final newline", "127.0.0.1:80\r\nlocalhost:443", []string{"127.0.0.1:80", "localhost:443"}},
		{"bom first line", "\uFEFF127.0.0.1:80\n", []string{"127.0.0.1:80"}},
		{"blank and space lines", "\n  \n\t127.0.0.1:80  \r\n\r\n", []string{"127.0.0.1:80"}},
		{"duplicates kept in order", "b.test:2\na.test:1\nb.test:2\n", []string{"b.test:2", "a.test:1", "b.test:2"}},
		{"ipv6 brackets", "[::1]:22\n[fe80::1%eth0]:80\n", []string{"[::1]:22", "[fe80::1%eth0]:80"}},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			got, errObj := ReadTargets(strings.NewReader(c.in))
			if errObj != nil {
				t.Fatalf("意外错误：%+v", errObj)
			}
			if strings.Join(addrs(got), ",") != strings.Join(c.want, ",") {
				t.Fatalf("得到 %v，期望 %v", addrs(got), c.want)
			}
		})
	}
}

func TestReadTargetsBadLines(t *testing.T) {
	cases := []struct {
		name string
		in   string
		line string
	}{
		{"two segment", "127.0.0.1:80\n127.0.0.1 80\n", "stdin 第 2 行"},
		{"comment", "# web\n127.0.0.1:80\n", "stdin 第 1 行"},
		{"trailing comment", "127.0.0.1:80 # web\n", "stdin 第 1 行"},
		{"comment shaped as target", "#web:80\n", "stdin 第 1 行"},
		{"port range", "\n\n127.0.0.1:80-90\n", "stdin 第 3 行"},
		{"cidr", "10.0.0.0/24:80\n", "stdin 第 1 行"},
		{"wildcard", "*:80\n", "stdin 第 1 行"},
		{"wildcard q", "web?.test:80\n", "stdin 第 1 行"},
		{"dash", "127.0.0.1:80\n - \n", "stdin 第 2 行"},
		{"invalid utf8", "127.0.0.1:80\n\xff:80\n", "stdin 第 2 行"},
		{"nul", "127.0.0.1:80\x00\n", "stdin 第 1 行"},
		{"bom mid input", "127.0.0.1:80\n\uFEFFlocalhost:80\n", "stdin 第 2 行"},
		{"bare ipv6", "::1:80\n", "stdin 第 1 行"},
		{"no port", "localhost\n", "stdin 第 1 行"},
		{"port zero", "localhost:0\n", "stdin 第 1 行"},
		{"empty host", ":80\n", "stdin 第 1 行"},
		{"first bad wins", "ok.test:1\nbad\nalso bad\n", "stdin 第 2 行"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			got, errObj := ReadTargets(strings.NewReader(c.in))
			if errObj == nil {
				t.Fatalf("应拒绝，得到 %v", addrs(got))
			}
			if got != nil {
				t.Fatalf("坏行时不得返回已通过的前缀：%v", addrs(got))
			}
			if errObj.Code != CodeInvalidInput || !strings.HasPrefix(errObj.Message, c.line+"：") {
				t.Fatalf("错误=%+v，期望前缀 %q", errObj, c.line)
			}
		})
	}
}

func TestReadTargetsEmpty(t *testing.T) {
	for _, in := range []string{"", "\n\n", "\uFEFF", "  \r\n\t\n"} {
		_, errObj := ReadTargets(strings.NewReader(in))
		if errObj == nil || errObj.Code != CodeInvalidInput || !strings.Contains(errObj.Message, "没有有效目标") {
			t.Fatalf("输入 %q：%+v", in, errObj)
		}
	}
	if _, errObj := ReadTargets(nil); errObj == nil || errObj.Code != CodeInvalidInput {
		t.Fatalf("nil reader：%+v", errObj)
	}
}

func TestReadTargetsIOError(t *testing.T) {
	_, errObj := ReadTargets(errReader{errors.New("stdin exploded")})
	if errObj == nil || errObj.Code != CodeIOError || !strings.Contains(errObj.Message, "stdin exploded") {
		t.Fatalf("%+v", errObj)
	}
	r := io.MultiReader(strings.NewReader("127.0.0.1:80\n"), errReader{errors.New("late failure")})
	if _, errObj := ReadTargets(r); errObj == nil || errObj.Code != CodeIOError {
		t.Fatalf("读到一半失败也应 io_error：%+v", errObj)
	}
}

func TestReadTargetsFinishesReadingAfterBadLine(t *testing.T) {
	r := strings.NewReader("bad\n" + strings.Repeat("localhost:80\n", 10000))
	_, errObj := ReadTargets(r)
	if errObj == nil || !strings.Contains(errObj.Message, "第 1 行") || r.Len() != 0 {
		t.Fatalf("error=%+v remaining=%d", errObj, r.Len())
	}
}

func TestReadTargetsReadFailureOverridesBadLine(t *testing.T) {
	for _, r := range []io.Reader{
		io.MultiReader(strings.NewReader("bad\n"), errReader{errors.New("late failure")}),
		strings.NewReader("bad\n" + strings.Repeat("a", maxTargetLine+1) + "\n"),
	} {
		targets, errObj := ReadTargets(r)
		if targets != nil || errObj == nil || errObj.Code != CodeIOError {
			t.Fatalf("targets=%v error=%+v", targets, errObj)
		}
	}
}

func TestReadTargetsLineLimit(t *testing.T) {
	long := strings.Repeat("a", maxTargetLine+1) + ":80\n"
	_, errObj := ReadTargets(strings.NewReader("127.0.0.1:80\n" + long))
	if errObj == nil || errObj.Code != CodeIOError || !strings.Contains(errObj.Message, "1 MiB") {
		t.Fatalf("%+v", errObj)
	}
	exact := strings.Repeat("a", maxTargetLine-3) + ":80"
	for _, input := range []string{exact, exact + "\n", exact + "\r\n", "\uFEFF" + exact + "\r\n"} {
		got, errObj := ReadTargets(strings.NewReader(input))
		if errObj != nil || len(got) != 1 {
			t.Fatalf("恰好 1 MiB 的行应可读：%+v", errObj)
		}
	}
	if _, errObj := ReadTargets(strings.NewReader(exact + "\r\r\n")); errObj == nil || errObj.Code != CodeIOError {
		t.Fatalf("CRLF 之前的额外 CR 应计入行长：%+v", errObj)
	}
}
