package core

import (
	"math"
	"testing"
	"time"
)

func TestLargeFiniteBackoffSaturatesWithoutNegativeDelay(t *testing.T) {
	for _, jitter := range []bool{false, true} {
		for _, random := range []float64{0, .5, .999999} {
			result := ComputeDelay(3, DelayConfig{Base: time.Second, Strategy: BackoffExponential, Factor: math.MaxFloat64, Jitter: jitter, RandFloat: func() float64 { return random }})
			if result.Computed <= 0 || result.Actual <= 0 {
				t.Fatalf("有限因子溢出变成无间隔：jitter=%v random=%v result=%+v", jitter, random, result)
			}
		}
	}
	zero := ComputeDelay(3, DelayConfig{Base: 0, Strategy: BackoffExponential, Factor: math.MaxFloat64})
	if zero.Actual != 0 || zero.Computed != 0 {
		t.Fatalf("零基础延迟被溢出改变：%+v", zero)
	}
	limited := ComputeDelay(3, DelayConfig{Base: time.Second, Strategy: BackoffExponential, Factor: math.MaxFloat64, MaxDelay: 5 * time.Second, Jitter: true, RandFloat: func() float64 { return .99 }})
	if limited.Computed != 5*time.Second || limited.Actual != 5*time.Second {
		t.Fatalf("封顶失效：%+v", limited)
	}
}
