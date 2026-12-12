package cliio_test

import (
	"io"
	"testing"

	"github.com/spf13/pflag"
	"github.com/xutils/xutils-go/internal/cliio"
)

func TestFlagError(t *testing.T) {
	for _, tt := range []struct{ arg, want string }{
		{"--bad", "未知选项 --bad"},
		{"-qx", "未知短选项 -x"},
		{"-n", "选项 --count 需要一个值。条数"},
		{"--count", "选项 --count 需要一个值。条数"},
		{"--count=bad", "选项 --count 的值 \"bad\" 无效。条数"},
		{"---bad", "选项格式错误：---bad"},
	} {
		fs := pflag.NewFlagSet("test", pflag.ContinueOnError)
		fs.SetOutput(io.Discard)
		fs.BoolP("quiet", "q", false, "安静模式")
		fs.IntP("count", "n", 1, "条数")
		err := fs.Parse([]string{tt.arg})
		if err == nil || cliio.FlagError(err) != tt.want {
			t.Errorf("%s: %v，期望 %s", tt.arg, err, tt.want)
		}
	}
}
