package core

import (
	"context"
	"math"
	rand "math/rand/v2"
	"os"
	"testing"
	"time"
)

func TestNewJitterSource_PCGMapping(t *testing.T) {
	for i := 0; i < 8; i++ {
		_ = rand.Float64()
	}
	cases := []struct {
		seed uint64
		bits uint64
	}{
		{seed: 0, bits: 0x3fefff682123e08a},
		{seed: 1, bits: 0x3fce84a6afb4a40c},
		{seed: ^uint64(0), bits: 0x3fefce155d15aaf2},
	}
	for _, tc := range cases {
		got := math.Float64bits(NewJitterSource(tc.seed)())
		if got != tc.bits {
			t.Errorf("PCG(%d, 0) 首个 Float64 位型=%x，期望 %x", tc.seed, got, tc.bits)
		}
	}
	const wantActual = time.Duration(869211595)
	got := ComputeDelay(1, DelayConfig{
		Base:      time.Second,
		Strategy:  BackoffConstant,
		Jitter:    true,
		RandFloat: NewJitterSource(1),
	})
	if got.Actual != wantActual {
		t.Fatalf("种子 1、常数 1s 的首次计划延迟=%s，期望 %s", got.Actual, wantActual)
	}
}

func TestNewJitterSource_IndependentInstances(t *testing.T) {
	a := NewJitterSource(9)
	b := NewJitterSource(9)
	first := a()
	if b() != first {
		t.Fatal("同一种子的新实例必须从序列起点开始")
	}
	second := a()
	if b() != second {
		t.Fatal("两个实例应各自推进，且同一种子的第 2 次抽样相同")
	}
	fresh := NewJitterSource(9)
	if fresh() != first {
		t.Fatal("第三个实例不得接着前一个实例的序列")
	}
}

func TestRetry_SeededPlanMatchesComputeDelay(t *testing.T) {
	cases := []struct {
		name     string
		seed     uint64
		strategy Strategy
		factor   float64
		max      time.Duration
		attempts int
		base     time.Duration
		capped   bool
	}{
		{name: "constant", seed: 1, strategy: BackoffConstant, factor: 2, attempts: 4, base: time.Second},
		{name: "linear", seed: 1, strategy: BackoffLinear, factor: 2, attempts: 4, base: time.Second},
		{name: "exponential", seed: 1, strategy: BackoffExponential, factor: 2, attempts: 5, base: time.Second},
		{name: "exponential-cap", seed: 0, strategy: BackoffExponential, factor: 2, max: 30 * time.Second, attempts: 7, base: time.Second, capped: true},
		{name: "seed-zero", seed: 0, strategy: BackoffConstant, factor: 2, attempts: 3, base: 200 * time.Millisecond},
		{name: "seed-max", seed: ^uint64(0), strategy: BackoffLinear, factor: 2, attempts: 3, base: 200 * time.Millisecond},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			cfg := DelayConfig{
				Base: tc.base, Strategy: tc.strategy, Factor: tc.factor, MaxDelay: tc.max, Jitter: true,
			}
			want := make([]time.Duration, 0, tc.attempts-1)
			src := NewJitterSource(tc.seed)
			cfg.RandFloat = src
			for n := 1; n < tc.attempts; n++ {
				bd := ComputeDelay(n, cfg)
				if tc.max > 0 && bd.Actual > tc.max {
					t.Fatalf("n=%d 超过封顶：%s", n, bd.Actual)
				}
				want = append(want, bd.Actual)
			}
			if tc.capped && want[len(want)-1] != 30*time.Second {
				t.Fatalf("种子 0 的第 6 次指数延迟应封顶到 30s，得到 %s", want[len(want)-1])
			}

			counter := &callCount{fn: NewJitterSource(tc.seed)}
			r := &seqRunner{results: repeatExits(tc.attempts, 1)}
			out := Retry(context.Background(), Options{
				MaxAttempts:   tc.attempts,
				Delay:         tc.base,
				Backoff:       tc.strategy,
				BackoffFactor: tc.factor,
				MaxDelay:      tc.max,
				Jitter:        true,
				Argv:          []string{"cmd"},
				Runner:        r,
				Sleep:         noSleep,
				RandFloat:     counter.call,
			})
			if counter.n != tc.attempts-1 {
				t.Fatalf("决定重试 %d 次应抽样 %d 次，得到 %d", tc.attempts-1, tc.attempts-1, counter.n)
			}
			if out.Report == nil || len(out.Report.History) != tc.attempts {
				t.Fatalf("history=%v", out.Report)
			}
			if out.Report.History[0].DelayBeforeMs != 0 {
				t.Fatalf("首次 delay_before=%g", out.Report.History[0].DelayBeforeMs)
			}
			for i, d := range want {
				got := out.Report.History[i+1].DelayBeforeMs
				if got != DurationMs(d) {
					t.Fatalf("第 %d 次计划延迟=%g，期望 %g（%s）", i+2, got, DurationMs(d), d)
				}
			}
		})
	}
}

func TestRetry_SampleOnceAndShareBreakdown(t *testing.T) {
	counter := &callCount{fn: NewJitterSource(42)}
	obs := &recObs{}
	var slept []time.Duration
	r := &seqRunner{results: repeatExits(4, 1)}
	out := Retry(context.Background(), Options{
		MaxAttempts:   4,
		Delay:         time.Second,
		Backoff:       BackoffExponential,
		BackoffFactor: 2,
		MaxDelay:      1500 * time.Millisecond,
		Jitter:        true,
		Argv:          []string{"cmd"},
		Runner:        r,
		Sleep: func(_ context.Context, d time.Duration, _ <-chan os.Signal) (os.Signal, error) {
			slept = append(slept, d)
			return nil, nil
		},
		RandFloat: counter.call,
		Observer:  obs,
	})
	if counter.n != 3 || len(obs.previews) != 3 || len(obs.verbose) != 3 || len(slept) != 3 {
		t.Fatalf("抽样=%d 预告=%d verbose=%d sleep=%d", counter.n, len(obs.previews), len(obs.verbose), len(slept))
	}
	for i := range obs.previews {
		if obs.previews[i] != obs.verbose[i].Actual || obs.previews[i] != slept[i] {
			t.Fatalf("第 %d 个间隔预告=%s verbose=%s sleep=%s", i, obs.previews[i], obs.verbose[i].Actual, slept[i])
		}
		if out.Report.History[i+1].DelayBeforeMs != DurationMs(obs.verbose[i].Actual) {
			t.Fatalf("history 与分解不一致：%g vs %s", out.Report.History[i+1].DelayBeforeMs, obs.verbose[i].Actual)
		}
		if obs.verbose[i].N != i+1 {
			t.Fatalf("verbose n=%d，期望 %d", obs.verbose[i].N, i+1)
		}
	}
}

func TestRetry_OutputModeDoesNotResample(t *testing.T) {
	run := func(obs Observer) []float64 {
		r := &seqRunner{results: repeatExits(3, 1)}
		out := Retry(context.Background(), Options{
			MaxAttempts: 3,
			Delay:       100 * time.Millisecond,
			Backoff:     BackoffLinear,
			Jitter:      true,
			Argv:        []string{"cmd"},
			Runner:      r,
			Sleep:       noSleep,
			RandFloat:   NewJitterSource(7),
			Observer:    obs,
		})
		if out.Report == nil || len(out.Report.History) != 3 {
			t.Fatalf("history=%v", out.Report)
		}
		got := make([]float64, len(out.Report.History))
		for i, rec := range out.Report.History {
			got[i] = rec.DelayBeforeMs
		}
		return got
	}
	quiet := run(nil)
	verbose := run(&recObs{})
	if len(quiet) != len(verbose) {
		t.Fatalf("长度 %d vs %d", len(quiet), len(verbose))
	}
	for i := range quiet {
		if quiet[i] != verbose[i] {
			t.Fatalf("quiet/json 与 verbose 的计划延迟不同：%v vs %v", quiet, verbose)
		}
	}
}

func TestRetry_NoRetryDoesNotSample(t *testing.T) {
	cases := []struct {
		name string
		opts Options
	}{
		{name: "first-success", opts: Options{MaxAttempts: 4, Jitter: true, Delay: time.Second, Backoff: BackoffConstant}},
		{name: "fail-on", opts: Options{MaxAttempts: 4, Jitter: true, Delay: time.Second, FailOnExit: []int{2}}},
		{name: "whitelist-miss", opts: Options{MaxAttempts: 4, Jitter: true, Delay: time.Second, RetryOnExit: []int{1}}},
		{name: "single-attempt", opts: Options{MaxAttempts: 1, Jitter: true, Delay: time.Second, Backoff: BackoffExponential, BackoffFactor: 2}},
	}
	exits := map[string]int{
		"first-success":  0,
		"fail-on":        2,
		"whitelist-miss": 3,
		"single-attempt": 1,
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			counter := &callCount{fn: func() float64 { t.Fatal("不重试不得抽样"); return 0 }}
			code := exits[tc.name]
			r := &seqRunner{results: []RunResult{{ExitCode: code}}}
			opts := tc.opts
			opts.Argv = []string{"cmd"}
			opts.Runner = r
			opts.Sleep = noSleep
			opts.RandFloat = counter.call
			opts.Observer = &recObs{}
			out := Retry(context.Background(), opts)
			if counter.n != 0 {
				t.Fatalf("抽样 %d 次", counter.n)
			}
			if r.runs != 1 || out.ExitCode != code {
				t.Fatalf("runs=%d exit=%d", r.runs, out.ExitCode)
			}
		})
	}
}

type callCount struct {
	n  int
	fn func() float64
}

func (c *callCount) call() float64 {
	c.n++
	if c.fn != nil {
		return c.fn()
	}
	return 0
}

type recObs struct {
	previews []time.Duration
	verbose  []DelayBreakdown
}

func (o *recObs) AttemptFailed(_, _, _ int, _, willRetry bool, nextDelay time.Duration) {
	if willRetry {
		o.previews = append(o.previews, nextDelay)
	}
}

func (o *recObs) AttemptSucceeded(_, _ int) {}

func (o *recObs) VerboseBackoff(d DelayBreakdown) { o.verbose = append(o.verbose, d) }

func (o *recObs) VerboseProcess(_, _, _ int) {}

func (o *recObs) Info(string) {}

func repeatExits(n, code int) []RunResult {
	out := make([]RunResult, n)
	for i := range out {
		out[i].ExitCode = code
	}
	return out
}
