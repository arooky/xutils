package core

import (
	"math"
	"testing"
	"time"
)

func TestComputeDelay_Constant(t *testing.T) {
	cfg := DelayConfig{Base: time.Second, Strategy: BackoffConstant, Factor: 2}
	for n := 1; n <= 5; n++ {
		got := ComputeDelay(n, cfg)
		if got.Actual != time.Second {
			t.Errorf("n=%d actual=%s, 期望 1s", n, got.Actual)
		}
		if got.Factor != 1 {
			t.Errorf("n=%d factor=%g, 期望 1", n, got.Factor)
		}
	}
}

func TestComputeDelay_Linear(t *testing.T) {
	cfg := DelayConfig{Base: time.Second, Strategy: BackoffLinear, Factor: 2}
	for n, want := range []time.Duration{time.Second, 2 * time.Second, 3 * time.Second} {
		got := ComputeDelay(n+1, cfg)
		if got.Actual != want {
			t.Errorf("n=%d actual=%s, 期望 %s", n+1, got.Actual, want)
		}
		if got.Factor != float64(n+1) {
			t.Errorf("n=%d factor=%g", n+1, got.Factor)
		}
	}
}

func TestComputeDelay_Exponential_Capped(t *testing.T) {
	cfg := DelayConfig{
		Base:     time.Second,
		Strategy: BackoffExponential,
		Factor:   2,
		MaxDelay: 30 * time.Second,
	}
	want := []time.Duration{
		time.Second, 2 * time.Second, 4 * time.Second, 8 * time.Second,
		16 * time.Second, 30 * time.Second, // n=6: 32s 封顶 30s
	}
	for i, w := range want {
		got := ComputeDelay(i+1, cfg)
		if got.Actual != w {
			t.Errorf("n=%d actual=%s, 期望 %s (factor=%g computed=%s)", i+1, got.Actual, w, got.Factor, got.Computed)
		}
	}
}

func TestComputeDelay_JitterRange(t *testing.T) {
	cfg := DelayConfig{
		Base:      time.Second,
		Strategy:  BackoffConstant,
		Jitter:    true,
		RandFloat: nil, // 真实随机
	}
	min := time.Duration(float64(time.Second) * 0.74)
	max := time.Duration(float64(time.Second) * 1.26)
	for i := 0; i < 200; i++ {
		got := ComputeDelay(1, cfg).Actual
		if got < min || got > max {
			t.Fatalf("jitter 越界：%s 不在 [%s, %s]", got, min, max)
		}
	}
}

func TestComputeDelay_JitterThenCap(t *testing.T) {
	// n=6 computed 32s → 封顶 30s；jitter +25% = 37.5s → 再封顶 30s。
	cfg := DelayConfig{
		Base:      time.Second,
		Strategy:  BackoffExponential,
		Factor:    2,
		MaxDelay:  30 * time.Second,
		Jitter:    true,
		RandFloat: func() float64 { return 0.999999 }, // 接近 +0.25
	}
	got := ComputeDelay(6, cfg)
	if got.Computed != 30*time.Second {
		t.Errorf("封顶前 computed=%s, 期望 30s", got.Computed)
	}
	if got.Actual != 30*time.Second {
		t.Errorf("jitter 后再封顶 actual=%s, 期望 30s", got.Actual)
	}
}

func TestComputeDelay_ZeroJitterInjected(t *testing.T) {
	cfg := DelayConfig{
		Base:      2 * time.Second,
		Strategy:  BackoffConstant,
		Jitter:    true,
		RandFloat: func() float64 { return 0.5 }, // frac=0
	}
	got := ComputeDelay(1, cfg)
	if got.Actual != 2*time.Second || got.Jitter != 0 {
		t.Errorf("零抖动：actual=%s jitter=%s", got.Actual, got.Jitter)
	}
}

func TestComputeDelay_FactorPow(t *testing.T) {
	cfg := DelayConfig{Base: time.Second, Strategy: BackoffExponential, Factor: 2}
	if math.Abs(ComputeDelay(4, cfg).Factor-8) > 1e-9 {
		t.Errorf("exponential n=4 factor 应为 8")
	}
}
