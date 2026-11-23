package core

import (
	"math"
	"time"

	rand "math/rand/v2"
)

// DelayConfig 是 attempt_delay(n) 的输入（n 为重试次序，1-based，首次重试 n=1）。
type DelayConfig struct {
	Base      time.Duration
	Strategy  Strategy
	Factor    float64
	MaxDelay  time.Duration // 0 = 不封顶
	Jitter    bool
	RandFloat func() float64 // 返回 [0,1)。nil 且开启 jitter 时用全局 Float64（默认仍随机）。诊断种子由 NewJitterSource 注入。
}

// NewJitterSource 为一次运行构造独立的 math/rand/v2 PRNG。
// 映射固定为 PCG(seed, 0)，即 rand.New(rand.NewPCG(seed, 0))。
// 不读取、不改写全局随机状态。返回的函数只供这一条重试循环使用。
// 多个实例若传入同一个 seed，会得到同一条抖动序列，从而削弱并发打散。
func NewJitterSource(seed uint64) func() float64 {
	r := rand.New(rand.NewPCG(seed, 0))
	return r.Float64
}

// DelayBreakdown 暴露计算过程，供 -v 详细日志（设计文档 §3.1）。
type DelayBreakdown struct {
	N        int
	Factor   float64
	Computed time.Duration // 封顶后、jitter 前
	Jitter   time.Duration // 可正可负
	Actual   time.Duration // 最终延迟（≥0，jitter 后再封顶）
}

// ComputeDelay 实现设计文档 §3.3：
//
//	attempt_delay(n) = min(max_delay, base × factor(n)) + jitter_offset
//	jitter 后再封顶一次（文档示例 n=6：37.5s→30s）。
func ComputeDelay(n int, cfg DelayConfig) DelayBreakdown {
	out := DelayBreakdown{N: n}
	if n < 1 {
		return out
	}
	out.Factor = delayFactor(n, cfg.Strategy, cfg.Factor)
	computed := float64(cfg.Base) * out.Factor
	if cfg.MaxDelay > 0 && computed > float64(cfg.MaxDelay) {
		computed = float64(cfg.MaxDelay)
	}
	if computed < 0 || math.IsNaN(computed) {
		computed = 0
	}
	if computed > float64(math.MaxInt64) {
		computed = float64(math.MaxInt64)
	}
	out.Computed = boundedDuration(computed)

	actual := computed
	if cfg.Jitter {
		rf := cfg.RandFloat
		if rf == nil {
			rf = rand.Float64
		}
		// uniform[-0.25, +0.25)：r∈[0,1) → r*0.5-0.25
		frac := rf()*0.5 - 0.25
		j := computed * frac
		out.Jitter = time.Duration(j)
		actual = computed + j
	}
	if actual < 0 {
		actual = 0
	}
	if cfg.MaxDelay > 0 && actual > float64(cfg.MaxDelay) {
		actual = float64(cfg.MaxDelay)
	}
	out.Actual = boundedDuration(actual)
	return out
}

// 浮点2^63不能直接转为Duration，否则变负数并意外跳过整个退避。
func boundedDuration(value float64) time.Duration {
	if math.IsNaN(value) || value <= 0 {
		return 0
	}
	if value >= float64(math.MaxInt64) {
		return time.Duration(math.MaxInt64)
	}
	return time.Duration(value)
}

func delayFactor(n int, strategy Strategy, backoffFactor float64) float64 {
	switch strategy {
	case BackoffLinear:
		return float64(n)
	case BackoffExponential:
		if backoffFactor < 1 {
			backoffFactor = 1
		}
		return math.Pow(backoffFactor, float64(n-1))
	default: // constant
		return 1
	}
}
