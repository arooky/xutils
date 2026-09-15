using System.Diagnostics;
using System.Runtime.InteropServices;
using Timex;

namespace Timex.Tests;

/// <summary>
/// ResourceSnapshot 测试：聚合为纯函数用合成数据确定性断言；真实采集仅 Windows 有效，
/// 非 Windows 平台用 OperatingSystem.IsWindows() 短路，不引 Xunit.SkippableFact 新依赖。
/// v0.3 起追加 Unix（Linux/macOS）getrusage 差值法：<see cref="UnixRUsage.TryBuildDelta"/> 为纯函数（类级不带
/// [SupportedOSPlatform]，平台限制只落在真正发 P/Invoke 的 Capture 上），故合成数据用例在任意平台都能跑；
/// 真实采集用例以正向平台守卫包裹，Windows 上自然不执行。
/// </summary>
public class ResourceSnapshotTests
{
    // ---- 聚合（纯函数）：峰值类取 max、CPU 取 avg，忽略 null 项 ----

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

    // ---- v0.3 Unix（Linux/macOS）：getrusage(RUSAGE_CHILDREN) 差值法 ----

    [Fact]
    public void Aggregate_UnixSnapshots_MaxRssTakesMax_CpuAndCountersTakeAverage()
    {
        // 合成 Unix 快照（MaxRssBytes 非 null 即走 Unix 聚合分支）：平均值均取整数，不涉舍入边界
        var a = new ResourceSnapshot(
            PeakWorkingSetBytes: 0, PeakPagedMemoryBytes: 0, UserCpuMs: 10, PrivilegedCpuMs: 4, TotalCpuMs: 14,
            MaxRssBytes: 1_000_000, MinorPageFaults: 10, MajorPageFaults: 2, VoluntaryContextSwitches: 4, InvoluntaryContextSwitches: 6);
        var b = new ResourceSnapshot(
            PeakWorkingSetBytes: 0, PeakPagedMemoryBytes: 0, UserCpuMs: 20, PrivilegedCpuMs: 8, TotalCpuMs: 28,
            MaxRssBytes: 3_000_000, MinorPageFaults: 20, MajorPageFaults: 4, VoluntaryContextSwitches: 8, InvoluntaryContextSwitches: 10);
        ResourceSnapshot? agg = ResourceSnapshot.Aggregate([a, null, b]);
        Assert.NotNull(agg);
        Assert.True(agg!.IsUnix);
        Assert.Equal(3_000_000L, agg.MaxRssBytes);            // ru_maxrss 为高水位，跨轮取最大
        Assert.Equal(15.0, agg.UserCpuMs);                    // CPU 取平均 (10+20)/2
        Assert.Equal(6.0, agg.PrivilegedCpuMs);
        Assert.Equal(21.0, agg.TotalCpuMs);
        Assert.Equal(15L, agg.MinorPageFaults);               // 每轮独立差值（非单调量），与 CPU 同取平均
        Assert.Equal(3L, agg.MajorPageFaults);
        Assert.Equal(6L, agg.VoluntaryContextSwitches);
        Assert.Equal(8L, agg.InvoluntaryContextSwitches);
        // Windows 专属的两个峰值字段在 Unix 无对应量，聚合后仍为 0
        Assert.Equal(0L, agg.PeakWorkingSetBytes);
        Assert.Equal(0L, agg.PeakPagedMemoryBytes);
    }

    [Fact]
    public void Aggregate_WindowsSnapshots_KeepUnixFieldsNull()
    {
        // 平台分派回归护栏：Windows 快照（MaxRssBytes 为 null）聚合后 Unix 字段仍为 null，不污染 schema
        var a = new ResourceSnapshot(100, 50, 10, 4, 14);
        var b = new ResourceSnapshot(300, 20, 20, 8, 28);
        ResourceSnapshot? agg = ResourceSnapshot.Aggregate([a, b]);
        Assert.NotNull(agg);
        Assert.False(agg!.IsUnix);
        Assert.Null(agg.MaxRssBytes);
        Assert.Null(agg.MinorPageFaults);
        Assert.Null(agg.VoluntaryContextSwitches);
    }

    [Fact]
    public void TryBuildDelta_SyntheticSnapshots_DifferencesWithRawMaxRss()
    {
        var before = new UnixRUsage.RUsage
        {
            UtimeSec = 1, UtimeUSec = 500_000,   // 1500 ms
            StimeSec = 0, StimeUSec = 250_000,   // 250 ms
            MaxRss = 1_000,                      // 高水位：不参与差值
            MinFlt = 10, MajFlt = 1, NvCsw = 5, NvIvCsw = 2,
        };
        var after = new UnixRUsage.RUsage
        {
            UtimeSec = 2, UtimeUSec = 0,         // 2000 ms → 差 500 ms
            StimeSec = 0, StimeUSec = 750_000,   // 750 ms → 差 500 ms
            MaxRss = 2_048,                      // 取 after 原值
            MinFlt = 30, MajFlt = 4, NvCsw = 12, NvIvCsw = 9,
        };
        ResourceSnapshot? delta = UnixRUsage.TryBuildDelta(before, after);
        Assert.NotNull(delta);
        Assert.Equal(500.0, delta!.UserCpuMs);
        Assert.Equal(500.0, delta.PrivilegedCpuMs);
        Assert.Equal(1000.0, delta.TotalCpuMs);
        Assert.Equal(20L, delta.MinorPageFaults);
        Assert.Equal(3L, delta.MajorPageFaults);
        Assert.Equal(7L, delta.VoluntaryContextSwitches);
        Assert.Equal(7L, delta.InvoluntaryContextSwitches);
        Assert.Equal(0L, delta.PeakWorkingSetBytes);
        Assert.Equal(0L, delta.PeakPagedMemoryBytes);
        // ru_maxrss 单位归一化：macOS 已是字节（原值），Linux 为 KB（×1024）
        Assert.Equal(OperatingSystem.IsMacOS() ? 2_048L : 2_048L * 1024, delta.MaxRssBytes);
        Assert.True(delta.IsUnix);
    }

    [Fact]
    public void TryBuildDelta_EqualMaxRss_LeavesMaxRssNull_ButKeepsUnixCounters()
    {
        // 高水位未抬高：不得把累计值宣传为该轮峰值；缺页计数仍在，IsUnix 仍为 true
        var before = new UnixRUsage.RUsage { UtimeSec = 1, MaxRss = 4_096, MinFlt = 10, MajFlt = 1, NvCsw = 2, NvIvCsw = 3 };
        var after = new UnixRUsage.RUsage { UtimeSec = 2, MaxRss = 4_096, MinFlt = 15, MajFlt = 1, NvCsw = 4, NvIvCsw = 5 };
        ResourceSnapshot? delta = UnixRUsage.TryBuildDelta(before, after);
        Assert.NotNull(delta);
        Assert.True(delta!.IsUnix);
        Assert.Null(delta.MaxRssBytes);
        Assert.Equal(5L, delta.MinorPageFaults);
        Assert.Equal(1000.0, delta.UserCpuMs);
    }

    [Fact]
    public void ParseVmHwm_ReadsKilobytesFromProcStatus()
    {
        const string status = "Name:\tsleep\nVmPeak:\t   8000 kB\nVmHWM:\t   2048 kB\nVmRSS:\t   1024 kB\n";
        Assert.Equal(2048L * 1024, UnixRUsage.ParseVmHwm(status));
        Assert.Null(UnixRUsage.ParseVmHwm("Name:\tfoo\n"));
        Assert.Null(UnixRUsage.ParseVmHwm(""));
    }

    [Fact]
    public void Aggregate_Unix_IgnoresNullMaxRssWhenTakingMax()
    {
        var known = new ResourceSnapshot(0, 0, 10, 4, 14, MaxRssBytes: 2_000_000, MinorPageFaults: 1, MajorPageFaults: 0, VoluntaryContextSwitches: 1, InvoluntaryContextSwitches: 0);
        var unknown = new ResourceSnapshot(0, 0, 20, 8, 28, MaxRssBytes: null, MinorPageFaults: 3, MajorPageFaults: 0, VoluntaryContextSwitches: 1, InvoluntaryContextSwitches: 0);
        ResourceSnapshot? agg = ResourceSnapshot.Aggregate([known, unknown]);
        Assert.NotNull(agg);
        Assert.Equal(2_000_000L, agg!.MaxRssBytes);
        Assert.Equal(2L, agg.MinorPageFaults);
    }

    [Fact]
    public void TryBuildDelta_UsecHighBitsFromMacOsPadding_AreTruncated()
    {
        // macOS 的 timeval.tv_usec 为 int32 + 4 字节填充，以 long 读取时填充位落在高 32 位；
        // 换算毫秒必须截断，否则 CPU 时间被污染成天文数字（Linux 的 tv_usec 值域 < 1e6，截断无损）
        var before = new UnixRUsage.RUsage { UtimeSec = 0, UtimeUSec = 0, StimeSec = 0, StimeUSec = 0, MaxRss = 1_024 };
        var after = new UnixRUsage.RUsage
        {
            UtimeSec = 0,
            UtimeUSec = 250_000 | (0x7FFF_1234L << 32),   // 低 32 位为真值，高位为填充垃圾
            StimeSec = 0,
            StimeUSec = 0,
            MaxRss = 2_048,
        };
        ResourceSnapshot? delta = UnixRUsage.TryBuildDelta(before, after);
        Assert.NotNull(delta);
        Assert.Equal(250.0, delta!.UserCpuMs);
        Assert.Equal(0.0, delta.PrivilegedCpuMs);
    }

    [Fact]
    public void TryBuildDelta_MissingOrImplausibleSnapshots_ReturnsNull()
    {
        var later = new UnixRUsage.RUsage { UtimeSec = 5, StimeSec = 0, MaxRss = 4_096, MinFlt = 10 };
        var earlier = new UnixRUsage.RUsage { UtimeSec = 1, StimeSec = 0, MaxRss = 4_096, MinFlt = 2 };
        // 快照失序（after < before）：RUSAGE_CHILDREN 单调不减，负差值即采集异常
        Assert.Null(UnixRUsage.TryBuildDelta(later, earlier));
        // maxrss 为 0：结构体仍可用，峰值未知（null），不再整块丢弃
        var zeroRss = new UnixRUsage.RUsage { MaxRss = 0 };
        ResourceSnapshot? zero = UnixRUsage.TryBuildDelta(zeroRss, zeroRss);
        Assert.NotNull(zero);
        Assert.True(zero!.IsUnix);
        Assert.Null(zero.MaxRssBytes);
        // 任一快照缺失（采集降级）：一律 null，等同 v0.2 的非 Windows 行为
        Assert.Null(UnixRUsage.TryBuildDelta(null, null));
        Assert.Null(UnixRUsage.TryBuildDelta(earlier, null));
        Assert.Null(UnixRUsage.TryBuildDelta(null, later));
    }

    [Fact]
    public void RUsage_StructLayout_MatchesKernelAbi()
    {
        // struct rusage 的 ABI 护栏：Linux x86_64 与 macOS arm64/x86_64 同为 144 字节（18 个 8 字节槽：
        // 两个 timeval 各占 16 + 14 个 long），故单一 blittable 声明即可覆盖两平台；
        // 尺寸或关键字段偏移一变即说明声明与内核结构体失配（差值会读到错位字段，且不报错只出错值）
        Assert.Equal(144, Marshal.SizeOf<UnixRUsage.RUsage>());
        Assert.Equal(32L, Marshal.OffsetOf<UnixRUsage.RUsage>(nameof(UnixRUsage.RUsage.MaxRss)).ToInt64());
        Assert.Equal(64L, Marshal.OffsetOf<UnixRUsage.RUsage>(nameof(UnixRUsage.RUsage.MinFlt)).ToInt64());
        Assert.Equal(72L, Marshal.OffsetOf<UnixRUsage.RUsage>(nameof(UnixRUsage.RUsage.MajFlt)).ToInt64());
        Assert.Equal(128L, Marshal.OffsetOf<UnixRUsage.RUsage>(nameof(UnixRUsage.RUsage.NvCsw)).ToInt64());
        Assert.Equal(136L, Marshal.OffsetOf<UnixRUsage.RUsage>(nameof(UnixRUsage.RUsage.NvIvCsw)).ToInt64());
    }

    [Fact]
    public void Capture_Unix_ReturnsSnapshot()
    {
        // 真实系统调用：仅在 Linux/macOS 执行（正向守卫，同时满足 CA1416）。
        // 尚未收割任何子进程时 RUSAGE_CHILDREN 可全为 0，故只断言调用成功（非 null）而不要求正值。
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            UnixRUsage.RUsage? usage = UnixRUsage.Capture();
            Assert.NotNull(usage);
            Assert.True(usage!.Value.MaxRss >= 0);
        }
    }

    [Fact]
    public async Task ExecuteOnce_Unix_RUsageDeltaOfLiveChildProcess()
    {
        // 端到端（不直接调平台限定 API，故无需守卫；Windows 走轮询分支，已由其它用例覆盖）
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(
            Fixtures.Brief.File, Fixtures.Brief.Args, timeout: null, runIndex: 1, CancellationToken.None, collectResources: true);
        Assert.NotNull(timing.Resources);
        ResourceSnapshot resources = timing.Resources!;
        Assert.True(resources.IsUnix);
        Assert.True(resources.MaxRssBytes > 0, $"ru_maxrss 应为正，实际 {resources.MaxRssBytes}");
        Assert.True(resources.UserCpuMs >= 0 && resources.PrivilegedCpuMs >= 0 && resources.TotalCpuMs >= 0);
        Assert.Equal(0L, resources.PeakWorkingSetBytes);
        Assert.NotNull(resources.MinorPageFaults);
        Assert.NotNull(resources.MajorPageFaults);
        Assert.NotNull(resources.VoluntaryContextSwitches);
        Assert.NotNull(resources.InvoluntaryContextSwitches);
    }

    [Fact]
    public async Task Execute_MultiRun_Unix_AggregatesAcrossRuns()
    {
        // 多轮串行：逐轮均采到快照，顶层聚合的 max rss 不小于任一单轮值（高水位单调不减）
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }
        TimexResult result = await CommandTimer.ExecuteAsync(
            Fixtures.Brief.File, Fixtures.Brief.Args, runs: 2, warmup: 0, timeout: null, CancellationToken.None, collectResources: true);
        Assert.NotNull(result.Resources);
        Assert.True(result.Resources!.IsUnix);
        long[] perRun = [.. result.Timings.Select(t => t.Resources?.MaxRssBytes ?? 0)];
        if (OperatingSystem.IsLinux())
        {
            Assert.All(perRun, rss => Assert.True(rss > 0, $"Linux 逐轮 VmHWM 应为正，实际 {rss}"));
            Assert.Equal(perRun.Max(), result.Resources.MaxRssBytes);
        }
        else
        {
            long[] known = [.. result.Timings.Select(t => t.Resources?.MaxRssBytes).Where(v => v is not null).Select(v => v!.Value)];
            if (known.Length == 0)
            {
                Assert.Null(result.Resources.MaxRssBytes);
            }
            else
            {
                Assert.Equal(known.Max(), result.Resources.MaxRssBytes);
            }
        }
    }
}
