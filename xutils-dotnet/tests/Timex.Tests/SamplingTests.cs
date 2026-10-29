using Timex;

namespace Timex.Tests;

/// <summary>
/// 自动采样的停止策略与执行循环。策略用纯函数锁住边界；循环注入测量结果，
/// 避免把挂钟抖动当成停止条件。真实进程见 <see cref="SamplingProcessTests"/>。
/// </summary>
public class SamplingPolicyTests
{
    [Fact]
    public void Decide_ExactTarget_StopsWithMinTime()
    {
        SamplingDecision decision = SamplingPolicy.Decide(100, completedRuns: 1, minTimeMs: 100, maxRuns: 10);
        Assert.True(decision.Stop);
        Assert.Equal(SamplingPolicy.StopMinTime, decision.Reason);
    }

    [Fact]
    public void Decide_BothConditionsInSameRun_PrefersMinTime()
    {
        SamplingDecision decision = SamplingPolicy.Decide(100, completedRuns: 5, minTimeMs: 100, maxRuns: 5);
        Assert.Equal(SamplingPolicy.StopMinTime, decision.Reason);
    }

    [Fact]
    public void Decide_ZeroDuration_DoesNotMeetPositiveTarget()
    {
        SamplingDecision once = SamplingPolicy.Decide(0, 1, minTimeMs: 1, maxRuns: 3);
        Assert.False(once.Stop);
        SamplingDecision done = SamplingPolicy.Decide(0, 3, minTimeMs: 1, maxRuns: 3);
        Assert.Equal(SamplingPolicy.StopMaxRuns, done.Reason);
    }

    [Fact]
    public void Decide_SubMillisecondUnrounded_IsNotCollapsedBeforeCompare()
    {
        // 0.0004 舍入到三位小数是 0。三轮未舍入之和 0.0012 ≥ 0.001，必须因 min_time 停止。
        SamplingDecision afterTwo = SamplingPolicy.Decide(0.0008, 2, minTimeMs: 0.001, maxRuns: 10);
        Assert.False(afterTwo.Stop);
        SamplingDecision afterThree = SamplingPolicy.Decide(0.0012, 3, minTimeMs: 0.001, maxRuns: 10);
        Assert.Equal(SamplingPolicy.StopMinTime, afterThree.Reason);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("100000", 100_000)]
    [InlineData("0002", 2)]
    [InlineData(" 12 ", 12)]
    public void ParseMaxRuns_AcceptsClosedRange(string token, int expected)
        => Assert.Equal(expected, SamplingPolicy.ParseMaxRuns(token));

    [Theory]
    [InlineData("0")]
    [InlineData("100001")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("+3")]
    public void ParseMaxRuns_RejectsOutOfRangeAndNonIntegers(string token)
    {
        TimexException e = Assert.Throws<TimexException>(() => SamplingPolicy.ParseMaxRuns(token));
        Assert.Equal("invalid_max_runs", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }
}

/// <summary>注入测量结果的执行循环：失败、排除、预热与取消都不依赖真实时钟。</summary>
public class SamplingLoopTests
{
    [Fact]
    public void ExactTarget_StopsWithoutFurtherRuns()
    {
        int started = 0;
        TimexResult result = Run(new SamplingBudget(100, 10), excludeFailures: false, warmup: 0,
            (index, collect, _) =>
            {
                started++;
                Assert.True(collect);
                return Task.FromResult(Measured(index, unrounded: 100, rounded: 100, exitCode: 0));
            });
        Assert.Equal(1, started);
        Assert.Equal(1, result.Runs);
        Assert.NotNull(result.Sampling);
        Assert.True(result.Sampling!.TargetMet);
        Assert.Equal(SamplingPolicy.StopMinTime, result.Sampling.StopReason);
        Assert.Equal(100, result.Sampling.ElapsedMs);
    }

    [Fact]
    public void BothConditionsSameRun_StopReasonIsMinTime()
    {
        TimexResult result = Run(new SamplingBudget(100, 5), excludeFailures: false, warmup: 0,
            (index, _, _) => Task.FromResult(Measured(index, unrounded: 20, rounded: 20, exitCode: 0)));
        Assert.Equal(5, result.Runs);
        Assert.Equal(100, result.Sampling!.ElapsedMs);
        Assert.True(result.Sampling.TargetMet);
        Assert.Equal(SamplingPolicy.StopMinTime, result.Sampling.StopReason);
    }

    [Fact]
    public void ZeroAndTinyDurations_UseUnroundedSumNotRoundedDuration()
    {
        TimexResult zeros = Run(new SamplingBudget(1000, 3), excludeFailures: false, warmup: 0,
            (index, _, _) => Task.FromResult(Measured(index, unrounded: 0, rounded: 0, exitCode: 0)));
        Assert.Equal(3, zeros.Runs);
        Assert.Equal(0, zeros.Sampling!.ElapsedMs);
        Assert.False(zeros.Sampling.TargetMet);
        Assert.Equal(SamplingPolicy.StopMaxRuns, zeros.Sampling.StopReason);

        TimexResult tiny = Run(new SamplingBudget(0.001, 10), excludeFailures: false, warmup: 0,
            (index, _, _) => Task.FromResult(Measured(index, unrounded: 0.0004, rounded: 0, exitCode: 0)));
        Assert.Equal(3, tiny.Runs);
        Assert.Equal(0.001, tiny.Sampling!.ElapsedMs);
        Assert.True(tiny.Sampling.TargetMet);
        Assert.Equal(SamplingPolicy.StopMinTime, tiny.Sampling.StopReason);
        Assert.Equal(0, tiny.Statistics.TotalMs);
    }

    [Fact]
    public void AllFailures_ConsumeBudget_AndStayInTimings()
    {
        TimexResult result = Run(new SamplingBudget(1000, 3), excludeFailures: false, warmup: 0,
            (index, _, _) => Task.FromResult(Measured(index, unrounded: 10.4, rounded: 10.4, exitCode: 7)));
        Assert.Equal(3, result.Runs);
        Assert.Equal(3, result.Timings.Count);
        Assert.Equal(3, result.Statistics.Count);
        Assert.Equal(3, result.Statistics.NonzeroRuns);
        Assert.Equal(31.2, result.Sampling!.ElapsedMs);
        Assert.False(result.Sampling.TargetMet);
        Assert.Equal(SamplingPolicy.StopMaxRuns, result.Sampling.StopReason);
    }

    [Fact]
    public void ExcludeFailures_DoesNotScheduleExtraSuccesses()
    {
        int started = 0;
        TimexResult result = Run(new SamplingBudget(1000, 3), excludeFailures: true, warmup: 0,
            (index, _, _) =>
            {
                started++;
                return Task.FromResult(Measured(index, unrounded: 10, rounded: 10, exitCode: 9));
            });
        Assert.Equal(3, started);
        Assert.Equal(3, result.Runs);
        Assert.Equal(3, result.Timings.Count);
        Assert.Equal(0, result.Statistics.Count);
        Assert.Equal(3, result.Statistics.NonzeroRuns);
        Assert.Equal(30, result.Sampling!.ElapsedMs);
    }

    [Fact]
    public void Warmup_IsExcludedFromBudgetRunsAndResources()
    {
        var seen = new List<(int Index, bool Collect)>();
        TimexResult result = Run(new SamplingBudget(25, 10), excludeFailures: false, warmup: 2,
            (index, collect, _) =>
            {
                seen.Add((index, collect));
                double raw = index == 0 ? 5_000 : 10;
                return Task.FromResult(Measured(index, raw, Math.Round(raw, 3), exitCode: 0));
            });
        Assert.Equal(new[] { (0, false), (0, false), (1, true), (2, true), (3, true) }, seen);
        Assert.Equal(2, result.WarmupRuns);
        Assert.Equal(3, result.Runs);
        Assert.Equal(30, result.Sampling!.ElapsedMs);
        Assert.True(result.Sampling.TargetMet);
        Assert.Equal(SamplingPolicy.StopMinTime, result.Sampling.StopReason);
        Assert.DoesNotContain(result.Timings, t => t.Run == 0);
    }

    [Fact]
    public async Task CancelAfterCurrentRun_DoesNotStartNext()
    {
        using var cts = new CancellationTokenSource();
        int started = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteAsync(
            "unused", [], runs: 1, warmup: 0, timeout: null, cts.Token,
            sampling: new SamplingBudget(10_000, 10),
            run: (index, _, _) =>
            {
                started++;
                cts.Cancel();
                return Task.FromResult(Measured(index, 10, 10, 0));
            }));
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task CancelDuringRun_DoesNotStartNext()
    {
        using var cts = new CancellationTokenSource();
        int started = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteAsync(
            "unused", [], runs: 1, warmup: 0, timeout: null, cts.Token,
            sampling: new SamplingBudget(10_000, 10),
            run: (_, _, token) =>
            {
                started++;
                throw new OperationCanceledException(token);
            }));
        Assert.Equal(1, started);
    }

    [Fact]
    public void HumanTrack_ShowsTargetElapsedAndStop_QuietStaysAverage()
    {
        TimexResult result = Run(new SamplingBudget(1000, 4), excludeFailures: false, warmup: 0,
            (index, _, _) => Task.FromResult(Measured(index, 10, 10, 0)));
        string human = result.ToHumanBlock(color: false);
        Assert.Contains("Sampling:", human);
        Assert.Contains("target", human);
        Assert.Contains("1000.0 ms", human);
        Assert.Contains("elapsed", human);
        Assert.Contains("met", human);
        Assert.Contains("no", human);
        Assert.Contains("max_runs", human);
        Assert.DoesNotContain("\e[", human);
        Assert.Equal("10.0", result.ToQuietLine());
    }

    private static TimexResult Run(
        SamplingBudget budget, bool excludeFailures, int warmup,
        CommandTimer.RunInvoker run)
        => CommandTimer.ExecuteAsync(
            "cmd", [], runs: 99, warmup, timeout: null, CancellationToken.None,
            collectResources: true, excludeFailures: excludeFailures, sampling: budget, run: run)
            .GetAwaiter().GetResult();

    private static MeasuredRun Measured(int index, double unrounded, double rounded, int exitCode)
        => new(new RunTiming(index, rounded, exitCode), unrounded);
}
