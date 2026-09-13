using System.Diagnostics;
using Timex;

namespace Timex.Tests;

/// <summary>
/// ResourceSnapshot 测试：聚合为纯函数用合成数据确定性断言；真实采集仅 Windows 有效，
/// 非 Windows 平台用 OperatingSystem.IsWindows() 短路，不引 Xunit.SkippableFact 新依赖。
/// </summary>
public class ResourceSnapshotTests
{
    // ---- 聚合（纯函数）：peak 取 max、CPU 取 avg，忽略 null 项 ----

    [Fact]
    public void Aggregate_EmptyOrAllNull_ReturnsNull()
    {
        Assert.Null(ResourceSnapshot.Aggregate([]));
        Assert.Null(ResourceSnapshot.Aggregate([null, null, null]));
    }

    [Fact]
    public void Aggregate_PeakTakesMax_CpuTakesAverage_IgnoresNulls()
    {
        var a = new ResourceSnapshot(PeakWorkingSetBytes: 100, PeakPagedMemoryBytes: 50, UserCpuMs: 10, PrivilegedCpuMs: 4, TotalCpuMs: 14);
        var b = new ResourceSnapshot(PeakWorkingSetBytes: 300, PeakPagedMemoryBytes: 20, UserCpuMs: 20, PrivilegedCpuMs: 8, TotalCpuMs: 28);
        ResourceSnapshot? agg = ResourceSnapshot.Aggregate([a, null, b]);
        Assert.NotNull(agg);
        Assert.Equal(300L, agg!.PeakWorkingSetBytes);   // 峰值内存取最大
        Assert.Equal(50L, agg.PeakPagedMemoryBytes);    // 峰值分页取最大
        Assert.Equal(15.0, agg.UserCpuMs);              // CPU 取平均 (10+20)/2
        Assert.Equal(6.0, agg.PrivilegedCpuMs);         // (4+8)/2
        Assert.Equal(21.0, agg.TotalCpuMs);             // (14+28)/2
    }

    [Fact]
    public void Aggregate_SingleSnapshot_ReturnsItself()
    {
        var only = new ResourceSnapshot(1024, 512, 3.5, 1.5, 5.0);
        ResourceSnapshot? agg = ResourceSnapshot.Aggregate([only]);
        Assert.Equal(only, agg);
    }

    // ---- 采集：非 Windows 短路返回 null；Windows 存活期轮询采样峰值 + 退出后读 CPU ----

    [Fact]
    public async Task SamplePeak_LiveProcess_CapturesPositivePeak()
    {
        // 拉起一个短暂运行（非瞬间）的命令，按生产路径轮询采样存活期峰值内存。
        // 用 Fixtures.Brief（非 echo）确保在跨类并行、CPU 争用下采样线程仍有足够存活窗口命中。
        var startInfo = new ProcessStartInfo(Fixtures.Brief.File) { UseShellExecute = false };
        foreach (string arg in Fixtures.Brief.Args)
        {
            startInfo.ArgumentList.Add(arg);
        }
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        long peakWorkingSet = 0;
        long peakPaged = 0;
        int pollInterval = 1;
        ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
        while (!process.WaitForExit(pollInterval))
        {
            ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
            pollInterval = Math.Min(pollInterval * 2, 50);
        }
        await process.WaitForExitAsync();
        if (!OperatingSystem.IsWindows())
        {
            // 非 Windows：SamplePeak 为空操作，峰值保持 0（不抛异常）
            Assert.Equal(0L, peakWorkingSet);
            return;
        }
        Assert.True(peakWorkingSet > 0, $"存活期轮询应采到正峰值工作集，实际 {peakWorkingSet}");
        ResourceSnapshot? snapshot = ResourceSnapshot.TryCapture(process, peakWorkingSet, peakPaged);
        Assert.NotNull(snapshot);
        Assert.True(snapshot!.PeakWorkingSetBytes > 0);
        Assert.True(snapshot.UserCpuMs >= 0 && snapshot.TotalCpuMs >= 0);
    }

    [Fact]
    public async Task TryCapture_UsesGivenPeaks_AndReadsPostExitCpu()
    {
        // 组合逻辑确定性验证：给定合成峰值应原样写入快照；CPU 时间取自退出后真实进程（非负）
        var startInfo = new ProcessStartInfo(Fixtures.Echo.File) { UseShellExecute = false };
        foreach (string arg in Fixtures.Echo.Args)
        {
            startInfo.ArgumentList.Add(arg);
        }
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        await process.WaitForExitAsync();
        ResourceSnapshot? snapshot = ResourceSnapshot.TryCapture(process, 4096, 2048);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(snapshot);
            return;
        }
        Assert.NotNull(snapshot);
        Assert.Equal(4096L, snapshot!.PeakWorkingSetBytes);
        Assert.Equal(2048L, snapshot.PeakPagedMemoryBytes);
        Assert.True(snapshot.TotalCpuMs >= 0);
    }
}
