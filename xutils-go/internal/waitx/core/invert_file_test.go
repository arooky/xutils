package core

import (
	"context"
	"io"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestInvertUnobservedFileCannotSucceed(t *testing.T) {
	for _, nonEmpty := range []bool{false, true} {
		testUnobservedFile(t, nonEmpty)
	}
}

func testUnobservedFile(t *testing.T, nonEmpty bool) {
	path := filepath.Join(t.TempDir(), "ready")
	put := func() {
		t.Helper()
		if err := os.WriteFile(path, []byte("ready"), 0600); err != nil {
			t.Fatal(err)
		}
	}
	put()
	check := func(label string, ctx context.Context, open func(string) (*os.File, error), want int) {
		t.Helper()
		opts := Options{Kind: KindFile, Target: path, Once: true, Invert: true, NonEmpty: nonEmpty}
		if !nonEmpty {
			opts.Contains = "ready"
		}
		opts.Probe = func(context.Context) ProbeResult { return inspectFile(ctx, opts, open) }
		result := Wait(context.Background(), opts)
		if result.ExitCode != want || result.Report.Satisfied != (want == 0) {
			t.Errorf("%s: %d %+v", label, result.ExitCode, result.Report)
		}
	}
	ctx := context.Background()
	check("读取错误", ctx, func(string) (*os.File, error) { return nil, io.ErrUnexpectedEOF }, ExitNotReady)
	check("权限", ctx, func(string) (*os.File, error) { return nil, os.ErrPermission }, ExitPermission)
	expired, stop := context.WithDeadline(ctx, time.Unix(1, 0))
	defer stop()
	check("超时", expired, openForProbe, ExitNotReady)
	cancelled, cancel := context.WithCancel(ctx)
	check("打开时取消", cancelled, func(path string) (*os.File, error) { cancel(); return openForProbe(path) }, ExitNotReady)
	// 注入另一个同内容文件的句柄，模拟打开后路径已替换。Windows 默认不允许重命名打开的文件。
	other := path + ".old"
	if err := os.WriteFile(other, []byte("ready"), 0600); err != nil {
		t.Fatal(err)
	}
	check("读取期间替换", ctx, func(string) (*os.File, error) { return openForProbe(other) }, ExitNotReady)
	check("仍含内容", ctx, openForProbe, ExitNotReady)
	if err := os.WriteFile(path, []byte("done"), 0600); err != nil {
		t.Fatal(err)
	}
	if nonEmpty {
		check("仍非空", ctx, openForProbe, ExitNotReady)
	} else {
		check("已无指定内容", ctx, openForProbe, ExitOK)
	}
	if err := os.Remove(path); err != nil {
		t.Fatal(err)
	}
	check("确认不存在", ctx, openForProbe, ExitOK)
}
