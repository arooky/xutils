using Timex;

namespace Timex.Tests;

/// <summary>
/// 统计汇总测试（纯函数）：min/max/avg/median/total 的计算与中位数奇偶分支，
/// 以及三位小数的精度约定（CommandTimer.ComputeStatistics）。
/// </summary>
public class StatisticsTests
{
    /// <summary>构造计时轮次列表（轮次序号自 1 递增，退出码统一为 0）。</summary>
    private static RunTiming[] Timings(params double[] durations)
        => [.. durations.Select((d, i) => new RunTiming(i + 1, d, 0))];

    [Fact]
    public void SingleSample_AllMetricsEqualThatSample()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(12.5));
        Assert.Equal(1, s.Count);
        Assert.Equal(12.5, s.MinMs);
        Assert.Equal(12.5, s.MaxMs);
        Assert.Equal(12.5, s.AvgMs);
        Assert.Equal(12.5, s.MedianMs);
        Assert.Equal(12.5, s.TotalMs);
    }

    [Fact]
    public void OddSampleCount_MedianIsMiddleOfSortedValues()
    {
        // 输入乱序：中位数取排序后的中间值（20），不受输入顺序影响
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(30, 10, 20));
        Assert.Equal(3, s.Count);
        Assert.Equal(10, s.MinMs);
        Assert.Equal(30, s.MaxMs);
        Assert.Equal(20, s.AvgMs);
        Assert.Equal(20, s.MedianMs);
        Assert.Equal(60, s.TotalMs);
    }

    [Fact]
    public void EvenSampleCount_MedianIsAverageOfTwoMiddleValues()
    {
        // 偶数轮次：中位数为中间两值（20、30）的平均 → 25
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(40, 10, 30, 20));
        Assert.Equal(4, s.Count);
        Assert.Equal(10, s.MinMs);
        Assert.Equal(40, s.MaxMs);
        Assert.Equal(25, s.AvgMs);
        Assert.Equal(25, s.MedianMs);
        Assert.Equal(100, s.TotalMs);
    }

    [Fact]
    public void TwoSamples_MedianIsTheirAverage()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(1.0, 2.0));
        Assert.Equal(1.5, s.MedianMs);
        Assert.Equal(1.5, s.AvgMs);
        Assert.Equal(3.0, s.TotalMs);
    }

    [Fact]
    public void EmptyInput_ReturnsAllZeroSummary()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics([]);
        Assert.Equal(0, s.Count);
        Assert.Equal(0, s.MinMs);
        Assert.Equal(0, s.MaxMs);
        Assert.Equal(0, s.AvgMs);
        Assert.Equal(0, s.MedianMs);
        Assert.Equal(0, s.TotalMs);
        // 空输入不足 20 样本：百分位无定义，为 null
        Assert.Null(s.P95Ms);
        Assert.Null(s.P99Ms);
    }

    [Fact]
    public void AggregatesRoundedToThreeDecimals()
    {
        // 除法引入的浮点尾差在汇总处收敛到三位小数（与逐轮耗时精度一致）
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(0.1, 0.2, 0.4));
        Assert.Equal(0.233, s.AvgMs);
        Assert.Equal(0.7, s.TotalMs);
        Assert.Equal(0.2, s.MedianMs);
    }

    [Fact]
    public void IdenticalSamples_MinMaxAvgMedianCoincide()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(7, 7, 7, 7, 7));
        Assert.Equal(5, s.Count);
        Assert.Equal(7, s.MinMs);
        Assert.Equal(7, s.MaxMs);
        Assert.Equal(7, s.AvgMs);
        Assert.Equal(7, s.MedianMs);
        Assert.Equal(35, s.TotalMs);
    }

    // ---- stddev_ms：样本标准差（N-1 无偏估计），全部用合成数据确定性断言 ----

    [Fact]
    public void Stddev_EmptyInput_IsZero()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics([]);
        Assert.Equal(0, s.StddevMs);
    }

    [Fact]
    public void Stddev_SingleSample_IsZero()
    {
        // N-1 分母在单点时无定义，按约定归 0
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(42));
        Assert.Equal(0, s.StddevMs);
    }

    [Fact]
    public void Stddev_Sample_1_2_3_IsOne()
    {
        // 样本标准差：mean=2，Σ(x-mean)²=2，var=2/(3-1)=1，σ=1.0
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(1, 2, 3));
        Assert.Equal(1.0, s.StddevMs);
    }

    [Fact]
    public void Stddev_IdenticalSamples_IsZero()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(7, 7, 7, 7));
        Assert.Equal(0, s.StddevMs);
    }

    [Fact]
    public void Stddev_RoundedToThreeDecimals()
    {
        // 样本σ([10,12,14,16])=sqrt(20/3)=2.58198... → 三位小数 2.582
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(10, 12, 14, 16));
        Assert.Equal(2.582, s.StddevMs);
    }

    [Fact]
    public void Stddev_IsOrderIndependent()
    {
        // Welford 在线算法与输入顺序无关：乱序输入得同样本标准差
        TimingStatistics ordered = CommandTimer.ComputeStatistics(Timings(1, 2, 3));
        TimingStatistics shuffled = CommandTimer.ComputeStatistics(Timings(3, 1, 2));
        Assert.Equal(ordered.StddevMs, shuffled.StddevMs);
    }

    // ---- p95_ms/p99_ms：线性插值百分位数（样本不足 20 时为 null），全部用合成数据确定性断言 ----

    [Fact]
    public void Percentile_CountBelow20_ReturnsNull()
    {
        // 19 个样本不足 20：百分位统计意义不足，p95/p99 均为 null
        double[] durations = [.. Enumerable.Range(1, 19).Select(i => (double)i)];
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(durations));
        Assert.Equal(19, s.Count);
        Assert.Null(s.P95Ms);
        Assert.Null(s.P99Ms);
    }

    [Fact]
    public void Percentile_Count20_LinearInterpolation()
    {
        // 20 个样本 1.0..20.0（升序）：
        // p95：rank=0.95*19=18.05 → sorted[18] + 0.05*(sorted[19]-sorted[18]) = 19 + 0.05*1 = 19.05
        // p99：rank=0.99*19=18.81 → sorted[18] + 0.81*(sorted[19]-sorted[18]) = 19 + 0.81*1 = 19.81
        double[] durations = [.. Enumerable.Range(1, 20).Select(i => (double)i)];
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(durations));
        Assert.Equal(20, s.Count);
        Assert.Equal(19.05, s.P95Ms);
        Assert.Equal(19.81, s.P99Ms);
    }

    [Fact]
    public void Percentile_AllSameValues()
    {
        // 20 个相同值：插值两端相等，p95=p99=该值
        double[] durations = [.. Enumerable.Repeat(7.0, 20)];
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(durations));
        Assert.Equal(7.0, s.P95Ms);
        Assert.Equal(7.0, s.P99Ms);
    }

    [Fact]
    public void FormatCommand_QuotesTokensWithWhitespace()
    {
        // result.command 需可复制回 shell 复现：含空白的 token 加引号
        Assert.Equal("dotnet build", CommandTimer.FormatCommand("dotnet", ["build"]));
        Assert.Equal("cmd /c \"echo hello\"", CommandTimer.FormatCommand("cmd", ["/c", "echo hello"]));
        Assert.Equal("tool \"\"", CommandTimer.FormatCommand("tool", [""]));
    }

    [Fact]
    public void NonzeroRuns_CountsFailedTimings_WithoutChangingOtherMetrics()
    {
        RunTiming[] timings =
        [
            new RunTiming(1, 10, 0),
            new RunTiming(2, 30, 3),
            new RunTiming(3, 20, 0),
        ];
        TimingStatistics included = CommandTimer.ComputeStatistics(timings);
        Assert.Equal(3, included.Count);
        Assert.Equal(20, included.AvgMs);
        Assert.Equal(1, included.NonzeroRuns);

        TimingStatistics excluded = CommandTimer.ComputeStatistics(timings, excludeFailures: true);
        Assert.Equal(2, excluded.Count);
        Assert.Equal(15, excluded.AvgMs);
        Assert.Equal(10, excluded.MinMs);
        Assert.Equal(20, excluded.MaxMs);
        Assert.Equal(1, excluded.NonzeroRuns);
    }

    [Fact]
    public void ExcludeFailures_AllFailed_YieldsEmptyStatisticsWithNonzeroCount()
    {
        TimingStatistics s = CommandTimer.ComputeStatistics(Timings(1, 2), excludeFailures: true);
        // Timings() 全部 exit 0，排除后仍为 2
        Assert.Equal(2, s.Count);
        Assert.Equal(0, s.NonzeroRuns);

        RunTiming[] failed = [new RunTiming(1, 5, 1), new RunTiming(2, 7, 2)];
        TimingStatistics empty = CommandTimer.ComputeStatistics(failed, excludeFailures: true);
        Assert.Equal(0, empty.Count);
        Assert.Equal(2, empty.NonzeroRuns);
        Assert.Equal(0, empty.AvgMs);
        Assert.Null(empty.P95Ms);
    }
}
