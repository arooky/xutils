package main

import (
	"bytes"
	"context"
	"io"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/cli"
)

func TestInterruptibleInput(t *testing.T) {
	r, w := io.Pipe()
	defer r.Close()
	source, producer := io.Pipe()
	defer producer.Close()
	defer source.Close()
	in := &interruptibleInput{reader: r, writer: w, source: source}
	var out, diag bytes.Buffer
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	if code := cli.RunContext(ctx, []string{"--jobs", "0", "-"}, &out, &diag, in, false); code != 3 || in.writer == nil {
		t.Fatal("参数错误时不应启动读取")
	}
	blocked := make(chan struct{})
	go func() {
		_, _ = producer.Write([]byte("missing\n"))
		close(blocked)
	}()
	done := make(chan int, 1)
	go func() {
		done <- cli.RunContext(ctx, []string{"--json", "-"}, &out, &diag, in, false)
	}()
	select {
	case <-blocked:
	case <-time.After(10 * time.Second):
		t.Fatal("未开始读取清单")
	}
	cancel()
	_ = r.CloseWithError(ctx.Err())
	select {
	case code := <-done:
		if code != 1 || !strings.Contains(out.String(), "\"result\": null") {
			t.Fatalf("阻塞读取未按取消处理 %d: %s", code, out.String())
		}
	case <-time.After(10 * time.Second):
		t.Fatal("等待生产者时无法中断")
	}
}
