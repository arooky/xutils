package cli

import (
	"bytes"
	"context"
	"github.com/xutils/xutils-go/internal/dnsx/core"
	"net"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func TestOrderedWindowDoesNotAccumulateBehindSlowFirst(t *testing.T) {
	var started atomic.Int32
	first := make(chan struct{})
	ready := make(chan struct{})
	done := make(chan int, 1)
	var stdout, stderr bytes.Buffer
	lookups := core.Lookups{IP: func(ctx context.Context, _ string, name string) ([]net.IP, error) {
		n := started.Add(1)
		if n == 4 {
			close(ready)
		}
		if strings.HasPrefix(name, "first.") {
			select {
			case <-first:
			case <-ctx.Done():
				return nil, ctx.Err()
			}
		}
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}}
	input := "first.test\n" + strings.Repeat("fast.test\n", 9999)
	go func() {
		done <- run([]string{"--type", "A", "--json", "--jobs", "4", "-"}, &stdout, &stderr, strings.NewReader(input), false, lookups, nil)
	}()
	select {
	case <-ready:
	case <-time.After(3 * time.Second):
		t.Fatal("有界窗口未启动4个任务")
	}
	time.Sleep(30 * time.Millisecond)
	if n := started.Load(); n != 4 {
		t.Errorf("首项未完成时仍启动%d个名字，产生无界积压", n)
	}
	close(first)
	select {
	case code := <-done:
		if code != 0 {
			t.Fatalf("%d %q", code, stderr.String())
		}
	case <-time.After(5 * time.Second):
		t.Fatal("窗口未完成")
	}
	if strings.Count(stdout.String(), `"tool":"dnsx"`) != 10000 {
		t.Fatal("有界窗口丢失/重复输出")
	}
}
