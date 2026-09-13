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

    [Fact]
    public void FormatCommand_QuotesTokensWithWhitespace()
    {
        // result.command 需可复制回 shell 复现：含空白的 token 加引号
        Assert.Equal("dotnet build", CommandTimer.FormatCommand("dotnet", ["build"]));
        Assert.Equal("cmd /c \"echo hello\"", CommandTimer.FormatCommand("cmd", ["/c", "echo hello"]));
        Assert.Equal("tool \"\"", CommandTimer.FormatCommand("tool", [""]));
    }
}
