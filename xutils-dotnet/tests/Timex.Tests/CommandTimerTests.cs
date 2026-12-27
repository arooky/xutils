using Timex;

namespace Timex.Tests;

/// <summary>
/// 跨平台的被计时命令夹具：Windows 走 cmd /c，Unix 走 /bin/sh -c。
/// timex 不经 shell 转发，因此 shell 本身作为被计时命令显式传入。
/// </summary>
internal static class Fixtures
{
    /// <summary>输出一行 hello 的快命令。</summary>
    internal static (string File, string[] Args) Echo { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "echo hello"])
        : ("/bin/sh", ["-c", "echo hello"]);

    /// <summary>以退出码 3 结束的命令（计时本身仍成功）。</summary>
    internal static (string File, string[] Args) ExitThree { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "exit 3"])
        : ("/bin/sh", ["-c", "exit 3"]);

    /// <summary>长时间不退出的命令（供超时终止用；输出丢弃以免污染测试控制台）。</summary>
    internal static (string File, string[] Args) Sleep { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "ping -n 30 127.0.0.1 >nul"])
        : ("/bin/sh", ["-c", "sleep 30"]);

    /// <summary>
    /// 短暂运行（约数百毫秒）的命令：供资源采集测试用。需足够长的存活期，
    /// 以便轮询采样在跨类并行、CPU 争用下仍能确定性地捕获到峰值内存（echo 类瞬间命令不可靠）。
    /// </summary>
    internal static (string File, string[] Args) Brief { get; } = OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "ping -n 2 127.0.0.1 >nul"])
        : ("/bin/sh", ["-c", "sleep 0.3"]);

    /// <summary>确定不存在的命令名。</summary>
    internal const string Missing = "nonexistent_cmd_xyz_12345";

    /// <summary>拼成 timex 命令行 token 序列（-- 之后的部分）。</summary>
    internal static string[] Tokens(this (string File, string[] Args) fixture)
        => [fixture.File, .. fixture.Args];

    /// <summary>单轮耗时的合理上界（毫秒）：仅用于容差断言，不做精确匹配。</summary>
    internal const double ReasonableMaxMs = 60_000;
}

/// <summary>
/// 计时执行骨架测试（真实拉起子进程）：耗时断言一律用容差（>0 且 &lt; 合理上界），
/// 不精确匹配毫秒值；超时、非 0 退出、多轮与预热的语义逐项验证。
/// </summary>
public class CommandTimerTests
{
    // ---- 单轮执行 ----

    [Fact]
    public async Task ExecuteOnce_Success_ExitCodeZeroAndPositiveDuration()
    {
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, timeout: null, runIndex: 1, CancellationToken.None);
        Assert.Equal(1, timing.Run);
        Assert.Equal(0, timing.ExitCode);
        Assert.True(timing.DurationMs > 0, $"耗时应为正值，实际 {timing.DurationMs}");
        Assert.True(timing.DurationMs < Fixtures.ReasonableMaxMs, $"耗时异常偏大：{timing.DurationMs}");
    }

    [Fact]
    public async Task ExecuteOnce_WarmupIndexZero_Recorded()
    {
        // 预热轮次以 runIndex 0 表达（其结果不进入 Timings）
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, timeout: null, runIndex: 0, CancellationToken.None);
        Assert.Equal(0, timing.Run);
    }

    [Fact]
    public async Task ExecuteOnce_NonZeroExitCode_TimingStillSucceeds()
    {
        // 被计时命令以 3 退出：计时这件事仍成功，退出码只体现在结果数据中
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(
            Fixtures.ExitThree.File, Fixtures.ExitThree.Args, timeout: null, runIndex: 1, CancellationToken.None);
        Assert.Equal(3, timing.ExitCode);
        Assert.True(timing.DurationMs > 0);
    }

    [Fact]
    public async Task ExecuteOnce_CommandNotFound_ThrowsExit1()
    {
        TimexException e = await Assert.ThrowsAsync<TimexException>(() => CommandTimer.ExecuteOnceAsync(
            Fixtures.Missing, [], timeout: null, runIndex: 1, CancellationToken.None));
        Assert.Equal("command_not_found", e.Code);
        Assert.Equal(ExitCodes.Failure, e.ExitCode);
    }

    // ---- 超时终止（退出码 124，对齐 GNU timeout） ----

    [Fact]
    public async Task ExecuteOnce_Timeout_KillsProcessTreeAndThrows124()
    {
        TimexException e = await Assert.ThrowsAsync<TimexException>(() => CommandTimer.ExecuteOnceAsync(
            Fixtures.Sleep.File, Fixtures.Sleep.Args,
            timeout: TimeSpan.FromMilliseconds(300), runIndex: 1, CancellationToken.None));
        Assert.Equal("timeout", e.Code);
        Assert.Equal(ExitCodes.Timeout, e.ExitCode);
        Assert.Equal(124, e.ExitCode);
        Assert.Contains("timed out after", e.Message);
    }

    [Fact]
    public async Task ExecuteOnce_TimeoutNotReached_CompletesNormally()
    {
        // 超时充裕：不触发终止，正常返回计时结果
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args,
            timeout: TimeSpan.FromSeconds(30), runIndex: 1, CancellationToken.None);
        Assert.Equal(0, timing.ExitCode);
    }

    [Fact]
    public async Task ExecuteOnce_ExternalCancellation_ThrowsOperationCanceled()
    {
        // 外部取消（Ctrl+C 语义）交由上层处理：不转成 timeout
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteOnceAsync(
            Fixtures.Sleep.File, Fixtures.Sleep.Args, timeout: null, runIndex: 1, cts.Token));
    }

    // ---- 多轮与预热 ----

    [Fact]
    public async Task Execute_MultipleRuns_TimingsCountAndSequentialIndexes()
    {
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, runs: 3, warmup: 0, timeout: null, CancellationToken.None);
        Assert.Equal(3, result.Runs);
        Assert.Equal(0, result.WarmupRuns);
        Assert.Equal(3, result.Timings.Count);
        Assert.Equal(new[] { 1, 2, 3 }, result.Timings.Select(t => t.Run).ToArray());
        Assert.All(result.Timings, t => Assert.True(t.DurationMs > 0 && t.DurationMs < Fixtures.ReasonableMaxMs));
        Assert.Equal(3, result.Statistics.Count);
    }

    [Fact]
    public async Task Execute_WarmupRuns_NotCountedInStatistics()
    {
        // 预热 2 轮 + 计时 2 轮：Timings 与统计只含计时轮次
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, runs: 2, warmup: 2, timeout: null, CancellationToken.None);
        Assert.Equal(2, result.WarmupRuns);
        Assert.Equal(2, result.Timings.Count);
        Assert.Equal(2, result.Statistics.Count);
        Assert.DoesNotContain(0, result.Timings.Select(t => t.Run));
    }

    [Fact]
    public async Task Execute_SingleRun_StatisticsConsistentWithOnlyTiming()
    {
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, runs: 1, warmup: 0, timeout: null, CancellationToken.None);
        RunTiming only = Assert.Single(result.Timings);
        Assert.Equal(only.DurationMs, result.Statistics.MinMs);
        Assert.Equal(only.DurationMs, result.Statistics.MaxMs);
        Assert.Equal(only.DurationMs, result.Statistics.MedianMs);
        Assert.Equal(only.DurationMs, result.Statistics.TotalMs);
    }

    [Fact]
    public async Task Execute_CommandFormattedIntoResult()
    {
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, runs: 1, warmup: 0, timeout: null, CancellationToken.None);
        Assert.Equal(CommandTimer.FormatCommand(Fixtures.Echo.File, Fixtures.Echo.Args), result.Command);
        Assert.StartsWith(Fixtures.Echo.File, result.Command);
    }

    [Fact]
    public async Task Execute_TimeoutAppliesToWarmupRun()
    {
        // 预热轮同样受 --timeout 约束：首轮即超时，不再进入计时轮
        TimexException e = await Assert.ThrowsAsync<TimexException>(() => CommandTimer.ExecuteAsync(
            Fixtures.Sleep.File, Fixtures.Sleep.Args,
            runs: 1, warmup: 1, timeout: TimeSpan.FromMilliseconds(300), CancellationToken.None));
        Assert.Equal(ExitCodes.Timeout, e.ExitCode);
    }

    [Fact]
    public async Task Execute_MultiRunStatistics_MinMaxBracketAllTimings()
    {
        // 统计与逐轮数据自洽：min ≤ 每轮 ≤ max，total ≈ 各轮之和
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Echo.File, Fixtures.Echo.Args, runs: 3, warmup: 0, timeout: null, CancellationToken.None);
        double[] durations = [.. result.Timings.Select(t => t.DurationMs)];
        Assert.All(durations, d => Assert.InRange(d, result.Statistics.MinMs!.Value, result.Statistics.MaxMs!.Value));
        Assert.Equal(durations.Sum(), result.Statistics.TotalMs, 3);
        Assert.Equal(durations.Average(), result.Statistics.AvgMs!.Value, 3);
    }
}
