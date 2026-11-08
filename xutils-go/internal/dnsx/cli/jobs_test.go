package cli

import (
	"bytes"
	"context"
	"errors"
	"io"
	"net"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func TestJobsInflightDoesNotExceedNAndOverlaps(t *testing.T) {
	const jobs = 2
	const total = 4
	var inflight atomic.Int32
	var maxIn atomic.Int32
	entered := make(chan struct{}, total)
	release := make(chan struct{})
	var calls atomic.Int32
	go func() {
		for i := 0; i < jobs; i++ {
			<-entered
		}
		close(release)
	}()
	lookup := func(context.Context, string, string) ([]net.IP, error) {
		calls.Add(1)
		n := inflight.Add(1)
		for {
			m := maxIn.Load()
			if n <= m || maxIn.CompareAndSwap(m, n) {
				break
			}
		}
		entered <- struct{}{}
		<-release
		inflight.Add(-1)
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	var b strings.Builder
	for i := 0; i < total; i++ {
		b.WriteString("n.test\n")
	}
	out, errb, exit := runBatchCLI(strings.NewReader(b.String()), nil, core.Lookups{IP: lookup}, "--jobs", "2", "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if calls.Load() != total {
		t.Fatalf("calls=%d", calls.Load())
	}
	if maxIn.Load() != jobs {
		t.Fatalf("同时在查 = %d，期望恰好 %d", maxIn.Load(), jobs)
	}
}

func TestJobsOutputFollowsInputWhenCompletionIsReversed(t *testing.T) {
	names := []string{"a.test", "b.test", "c.test"}
	started := make(chan string, len(names))
	finished := make(chan string, len(names))
	gates := map[string]chan struct{}{
		"a.test": make(chan struct{}),
		"b.test": make(chan struct{}),
		"c.test": make(chan struct{}),
	}
	orderErr := make(chan string, 1)
	go func() {
		seen := map[string]bool{}
		for len(seen) < len(names) {
			seen[<-started] = true
		}
		for _, name := range []string{"c.test", "b.test", "a.test"} {
			close(gates[name])
			got := <-finished
			if got != name {
				orderErr <- got + " != " + name
				return
			}
		}
	}()
	lookup := func(_ context.Context, _, host string) ([]net.IP, error) {
		started <- host
		select {
		case <-gates[host]:
		case <-time.After(3 * time.Second):
			return nil, errors.New("等待放行超时")
		}
		finished <- host
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	in := strings.Join(names, "\n") + "\n"
	out, errb, exit := runBatchCLI(strings.NewReader(in), nil, core.Lookups{IP: lookup}, "--jobs", "3", "--json", "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	select {
	case msg := <-orderErr:
		t.Fatal(msg)
	default:
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 3 || envs[0].Result.Name != "a.test" || envs[1].Result.Name != "b.test" || envs[2].Result.Name != "c.test" {
		t.Fatalf("输出未按输入顺序：%s", out)
	}
}

func TestJobsKeepsDuplicateNames(t *testing.T) {
	var calls atomic.Int32
	lookup := func(context.Context, string, string) ([]net.IP, error) {
		calls.Add(1)
		return []net.IP{net.ParseIP("192.0.2.9")}, nil
	}
	out, errb, exit := runBatchCLI(strings.NewReader("dup.test\ndup.test\n"), nil, core.Lookups{IP: lookup}, "--jobs", "2", "--json", "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	if calls.Load() != 2 {
		t.Fatalf("重复名字应查两次，calls=%d", calls.Load())
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 2 || envs[0].Result.Name != "dup.test" || envs[1].Result.Name != "dup.test" {
		t.Fatalf("%s", out)
	}
}

func TestJobsOneMatchesOmittedBytes(t *testing.T) {
	fixed := time.Unix(1_700_000_000, 0)
	lookup := func(context.Context, string, string) ([]net.IP, error) {
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	in := "alpha.test\nbeta.test\n"
	modes := [][]string{
		{"--type", "A", "-"},
		{"-q", "--type", "A", "-"},
		{"--json", "--type", "A", "-"},
	}
	for _, mode := range modes {
		lookups := core.Lookups{IP: lookup, Now: func() time.Time { return fixed }}
		omit, errOmit, exitOmit := runBatchCLI(strings.NewReader(in), nil, lookups, mode...)
		with, errWith, exitWith := runBatchCLI(strings.NewReader(in), nil, lookups, append([]string{"--jobs", "1"}, mode...)...)
		if exitOmit != core.ExitOK || exitWith != core.ExitOK {
			t.Fatalf("mode=%v omit=%d with=%d err=%q %q", mode, exitOmit, exitWith, errOmit, errWith)
		}
		if omit != with || errOmit != errWith {
			t.Fatalf("mode=%v stdout 或 stderr 不一致\nomit=%q\nwith=%q\nerrOmit=%q\nerrWith=%q", mode, omit, with, errOmit, errWith)
		}
	}
}

func TestJobsTimeoutStartsAtLookupAndAggregates(t *testing.T) {
	timeout := 400 * time.Millisecond
	hold := 150 * time.Millisecond
	var started sync.WaitGroup
	started.Add(2)
	release := make(chan struct{})
	var thirdRemain atomic.Int64
	lookup := func(ctx context.Context, _, host string) ([]net.IP, error) {
		if host == "third.test" {
			if dl, ok := ctx.Deadline(); ok {
				thirdRemain.Store(int64(time.Until(dl)))
			}
			return []net.IP{net.ParseIP("192.0.2.3")}, nil
		}
		started.Done()
		select {
		case <-release:
		case <-ctx.Done():
			return nil, ctx.Err()
		}
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	go func() {
		started.Wait()
		time.Sleep(hold)
		close(release)
	}()
	out, errb, exit := runBatchCLI(strings.NewReader("hold-a.test\nhold-b.test\nthird.test\n"), nil, core.Lookups{IP: lookup}, "--jobs", "2", "--timeout", timeout.String(), "--json", "--type", "A", "-")
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q out=%s", exit, errb, out)
	}
	remain := time.Duration(thirdRemain.Load())
	if remain < timeout-50*time.Millisecond {
		t.Fatalf("排队中的名字超时从开始查询时计算，剩余 %s，超时预算 %s", remain, timeout)
	}
	envs := decodeJSONL(t, out)
	if len(envs) != 3 || envs[2].Result.Name != "third.test" {
		t.Fatalf("顺序：%s", out)
	}

	var calls atomic.Int32
	slow := func(ctx context.Context, _, host string) ([]net.IP, error) {
		calls.Add(1)
		if host == "slow.test" {
			<-ctx.Done()
			return nil, ctx.Err()
		}
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	out, _, exit = runBatchCLI(strings.NewReader("slow.test\nok.test\n"), nil, core.Lookups{IP: slow}, "--jobs", "2", "--timeout", "150ms", "--json", "--type", "A", "-")
	if exit != core.ExitTimeout {
		t.Fatalf("聚合应为 124，得到 %d out=%s", exit, out)
	}
	if calls.Load() != 2 {
		t.Fatalf("calls=%d", calls.Load())
	}
	envs = decodeJSONL(t, out)
	if len(envs) != 2 || envs[0].Error == nil || envs[0].Error.Code != core.CodeTimeout || !envs[1].OK || envs[0].Result.Name != "slow.test" {
		t.Fatalf("超时聚合顺序：%s", out)
	}
}

func TestJobsCancelWritesPrefixAndStopsDispatch(t *testing.T) {
	base, cancel := context.WithCancel(context.Background())
	defer cancel()
	bStarted := make(chan struct{})
	var calls sync.Map
	lookup := func(ctx context.Context, _, host string) ([]net.IP, error) {
		calls.Store(host, true)
		switch host {
		case "a.test":
			<-bStarted
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		case "b.test":
			close(bStarted)
			<-ctx.Done()
			return nil, ctx.Err()
		default:
			t.Errorf("取消后不得派发 %s", host)
			return nil, errors.New("dispatched")
		}
	}
	out := &cancelOnFirstWrite{cancel: cancel}
	var errb bytes.Buffer
	exit := run([]string{"--jobs", "2", "--type", "A", "-"}, out, &errb, strings.NewReader("a.test\nb.test\nc.test\n"), false, core.Lookups{IP: lookup}, base)
	if exit != core.ExitInterrupted {
		t.Fatalf("exit=%d err=%q out=%q", exit, errb.String(), out.String())
	}
	text := out.String()
	if !strings.Contains(text, "a.test") {
		t.Fatalf("应写出已完成前缀：%q", text)
	}
	if strings.Contains(text, "b.test") || strings.Contains(text, "c.test") {
		t.Fatalf("不得写出未完成或未派发的名字：%q", text)
	}
	if _, ok := calls.Load("c.test"); ok {
		t.Fatal("c.test 被派发")
	}
}

func TestJobsBrokenPipeCancelsRemaining(t *testing.T) {
	bStarted := make(chan struct{})
	var sawCancel atomic.Bool
	var cStarted atomic.Bool
	lookup := func(ctx context.Context, _, host string) ([]net.IP, error) {
		switch host {
		case "a.test":
			<-bStarted
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		case "b.test":
			close(bStarted)
			<-ctx.Done()
			sawCancel.Store(true)
			return nil, ctx.Err()
		default:
			cStarted.Store(true)
			return []net.IP{net.ParseIP("192.0.2.1")}, nil
		}
	}
	var errb bytes.Buffer
	exit := run([]string{"--jobs", "2", "--type", "A", "-"}, failWriter{}, &errb, strings.NewReader("a.test\nb.test\nc.test\n"), false, core.Lookups{IP: lookup}, nil)
	if exit != core.ExitNo {
		t.Fatalf("exit=%d err=%q", exit, errb.String())
	}
	if !strings.Contains(errb.String(), "io_error") {
		t.Fatalf("stderr=%q", errb.String())
	}
	if !sawCancel.Load() {
		t.Fatal("断管后未取消在途查询")
	}
	if cStarted.Load() {
		t.Fatal("断管后仍派发了后续名字")
	}
}

func TestJobsRejectedBeforeStdin(t *testing.T) {
	cases := []struct {
		name string
		args []string
		code int
		frag string
	}{
		{"single name", []string{"--jobs", "2", "localhost"}, core.ExitUsage, "--jobs 只能与 stdin 批量"},
		{"zero", []string{"--jobs", "0", "-"}, core.ExitInvalidInput, "1–64"},
		{"above", []string{"--jobs", "65", "-"}, core.ExitInvalidInput, "1–64"},
		{"abc", []string{"--jobs", "abc", "-"}, core.ExitInvalidInput, "1–64"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			cr := &countReader{r: strings.NewReader("ok.test\n")}
			out, errb, exit := runBatchCLI(cr, nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
				t.Fatal("校验失败不得查询")
				return nil, nil
			}}, append([]string{"--json"}, c.args...)...)
			if exit != c.code {
				t.Fatalf("exit=%d 期望 %d err=%q out=%s", exit, c.code, errb, out)
			}
			if cr.n != 0 {
				t.Fatalf("不得读取 stdin，读了 %d 次", cr.n)
			}
			if !strings.Contains(errb, c.frag) {
				t.Fatalf("stderr=%q", errb)
			}
		})
	}
}

func TestJobsBadLineStillQueriesNothing(t *testing.T) {
	var calls atomic.Int32
	_, _, exit := runBatchCLI(strings.NewReader("ok.test\nfoo bar\n"), nil, core.Lookups{IP: func(context.Context, string, string) ([]net.IP, error) {
		calls.Add(1)
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}}, "--jobs", "4", "--type", "A", "-")
	if exit != core.ExitInvalidInput || calls.Load() != 0 {
		t.Fatalf("exit=%d calls=%d", exit, calls.Load())
	}
}

func TestJobsVerboseLinesDoNotInterleave(t *testing.T) {
	const n = 4
	entered := make(chan struct{}, n)
	release := make(chan struct{})
	go func() {
		for i := 0; i < n; i++ {
			<-entered
		}
		close(release)
	}()
	lookup := func(context.Context, string, string) ([]net.IP, error) {
		entered <- struct{}{}
		<-release
		return []net.IP{net.ParseIP("192.0.2.1")}, nil
	}
	ow := &overlapWriter{}
	var names strings.Builder
	for i := 0; i < n; i++ {
		names.WriteString("v.test\n")
	}
	var out bytes.Buffer
	exit := run([]string{"--jobs", "4", "-v", "--type", "A", "-"}, &out, ow, strings.NewReader(names.String()), false, core.Lookups{IP: lookup}, nil)
	if exit != core.ExitOK {
		t.Fatalf("exit=%d err=%q", exit, ow.String())
	}
	if ow.max.Load() != 1 {
		t.Fatalf("stderr 写并发进入 %d 次", ow.max.Load())
	}
	text := ow.String()
	lines := strings.Split(strings.TrimSuffix(text, "\n"), "\n")
	if len(lines) != n {
		t.Fatalf("诊断行数=%d\n%s", len(lines), text)
	}
	for _, line := range lines {
		if !strings.HasPrefix(line, "dnsx: lookup ") || strings.Contains(line, "\n") {
			t.Fatalf("诊断行被拆开：%q", line)
		}
	}
}

func TestJobsStubDelayBeatsSerial(t *testing.T) {
	addr := dnstest.Start(t)
	in := strings.Repeat("delay.dnsx-stub.test\n", 4)
	runOnce := func(extra ...string) (time.Duration, string) {
		args := []string{"--type", "A", "--server", addr, "--json"}
		args = append(args, extra...)
		args = append(args, "-")
		start := time.Now()
		out, errb, exit := runBatchCLI(strings.NewReader(in), nil, core.Lookups{}, args...)
		elapsed := time.Since(start)
		if exit != core.ExitOK {
			t.Fatalf("args=%v exit=%d err=%q out=%s", args, exit, errb, out)
		}
		envs := decodeJSONL(t, out)
		if len(envs) != 4 {
			t.Fatalf("应保留 4 个重复名字，得到 %d", len(envs))
		}
		for i, env := range envs {
			if env.Result == nil || env.Result.Name != "delay.dnsx-stub.test" || len(env.Result.Records) != 1 {
				t.Fatalf("第 %d 行：%+v", i, env.Result)
			}
		}
		return elapsed, out
	}
	serial, _ := runOnce()
	parallel, _ := runOnce("--jobs", "4")
	if serial < 3*dnstest.StubDelay/2 {
		t.Fatalf("串行耗时 %s 过短，桩延迟可能没生效", serial)
	}
	if parallel >= serial || parallel > serial*2/3 {
		t.Fatalf("并发 %s 未明显小于串行 %s", parallel, serial)
	}
}

type cancelOnFirstWrite struct {
	mu     sync.Mutex
	buf    bytes.Buffer
	once   sync.Once
	cancel context.CancelFunc
}

func (c *cancelOnFirstWrite) Write(p []byte) (int, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	n, err := c.buf.Write(p)
	c.once.Do(func() { c.cancel() })
	return n, err
}

func (c *cancelOnFirstWrite) String() string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.buf.String()
}

type overlapWriter struct {
	active atomic.Int32
	max    atomic.Int32
	mu     sync.Mutex
	buf    bytes.Buffer
}

func (o *overlapWriter) Write(p []byte) (int, error) {
	n := o.active.Add(1)
	for {
		m := o.max.Load()
		if n <= m || o.max.CompareAndSwap(m, n) {
			break
		}
	}
	time.Sleep(2 * time.Millisecond)
	o.active.Add(-1)
	o.mu.Lock()
	defer o.mu.Unlock()
	return o.buf.Write(p)
}

func (o *overlapWriter) String() string {
	o.mu.Lock()
	defer o.mu.Unlock()
	return o.buf.String()
}

// 保证 overlapWriter 实现 io.Writer，避免测试替身漏方法时才在运行期暴露。
var _ io.Writer = (*overlapWriter)(nil)
