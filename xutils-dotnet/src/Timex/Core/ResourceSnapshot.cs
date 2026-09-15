using System.ComponentModel;
using System.Diagnostics;

namespace Timex;

/// <summary>
/// 被计时命令的资源用量快照（conventions §3.1：人类轨与机器轨同源）。双轨同源的平台差异只体现在“哪些字段有值”：
/// <para>
/// Windows（v0.2 起，零 P/Invoke）分两阶段采集：<see cref="PeakWorkingSetBytes"/>/<see cref="PeakPagedMemoryBytes"/>
/// 在进程存活期由 <see cref="SamplePeak"/> 轮询采样（.NET 在进程退出后会关闭内存查询句柄，PeakWorkingSet64 届时抛
/// InvalidOperationException 无法读取），CPU 时间则在退出后由 <see cref="TryCapture"/> 读取（GetProcessTimes 作用于
/// 已退出进程句柄，可靠）。OS 内部维护真实峰值且单调不减，故最后一次存活期采样≈最终峰值：采样与真实退出之间存在
/// ≤ 轮询间隔的盲区，报告值恒为真峰值的下界（绝不高估，但存活期极短的命令可能低报）；Unix 扩展字段一律为 null。
/// </para>
/// <para>
/// Linux/macOS（v0.3 起）由 <see cref="UnixRUsage"/> 以 getrusage(RUSAGE_CHILDREN) 差值法采集：
/// CPU 时间、缺页与上下文切换为差值，<see cref="MaxRssBytes"/> 为高水位原值（已按平台归一化为字节），
/// Windows 专属的两个峰值字段无对应量、恒为 0。<see cref="MaxRssBytes"/> 是否为 null 即平台判据（消费方据此选字段集）。
/// </para>
/// 其余平台一律降级为 null（未采集或采集失败，schema 形状不变）。CPU 时间单位为毫秒，保留三位小数。
/// </summary>
/// <param name="PeakWorkingSetBytes">峰值工作集（物理内存）字节数；仅 Windows 采集，Unix 恒为 0。</param>
/// <param name="PeakPagedMemoryBytes">峰值分页内存字节数；仅 Windows 采集，Unix 恒为 0。</param>
/// <param name="UserCpuMs">用户态 CPU 时间（毫秒）。</param>
/// <param name="PrivilegedCpuMs">内核态 CPU 时间（毫秒）。</param>
/// <param name="TotalCpuMs">总 CPU 时间（毫秒）= 用户态 + 内核态。</param>
/// <param name="MaxRssBytes">最大常驻集（ru_maxrss，已归一化为字节）；仅 Linux/macOS 采集，Windows 为 null。</param>
/// <param name="MinorPageFaults">软缺页次数（ru_minflt）；仅 Linux/macOS 采集，Windows 为 null。</param>
/// <param name="MajorPageFaults">硬缺页次数（ru_majflt）；仅 Linux/macOS 采集，Windows 为 null。</param>
/// <param name="VoluntaryContextSwitches">自愿上下文切换次数（ru_nvcsw）；仅 Linux/macOS 采集，Windows 为 null。</param>
/// <param name="InvoluntaryContextSwitches">非自愿上下文切换次数（ru_nivcsw）；仅 Linux/macOS 采集，Windows 为 null。</param>
internal sealed record ResourceSnapshot(
    long PeakWorkingSetBytes,
    long PeakPagedMemoryBytes,
    double UserCpuMs,
    double PrivilegedCpuMs,
    double TotalCpuMs,
    // v0.3 Unix 扩展字段（getrusage 差值法；Windows 路径保持 null，字段恒存在于 JSON 轨以稳定 schema）
    long? MaxRssBytes = null,
    long? MinorPageFaults = null,
    long? MajorPageFaults = null,
    long? VoluntaryContextSwitches = null,
    long? InvoluntaryContextSwitches = null)
{
    /// <summary>
    /// 平台判据：Unix 成功采集时缺页计数恒为数字（可为 0）。v0.4 起 max_rss_bytes 可在未创新高时为 null，
    /// 故不再用它区分 Windows/Unix。
    /// </summary>
    internal bool IsUnix => MinorPageFaults is not null;

    /// <summary>
    /// 资源采集的平台支持面（v0.3）：Windows 存活期轮询 + Linux/macOS getrusage 差值法，其余平台降级为 null。
    /// 人类轨“不支持”说明与 Cli 层 -v 提示共用此单一判据，避免平台名单在两处漂移。
    /// </summary>
    internal static bool PlatformSupported
        => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    /// <summary>
    /// 存活期峰值内存采样（须在进程退出前、轮询等待期间调用）：刷新并读取 PeakWorkingSet64 /
    /// PeakPagedMemorySize64，与已累计值取较大者。尽力而为：进程已退出或无权访问时静默忽略
    /// （至多导致该次采样落空，绝不影响计时主流程）。非 Windows 为空操作。
    /// 采样只在进程确证存活时进行，故累计值恒为真峰值的下界：最后一次采样与真实退出之间存在
    /// ≤ 轮询间隔的盲区，存活期短于首次采样间隔的亚毫秒进程可能只采到一次极小值（低报，绝不高估）。
    /// </summary>
    internal static void SamplePeak(Process process, ref long peakWorkingSet, ref long peakPaged)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            process.Refresh();
            long workingSet = process.PeakWorkingSet64;
            long paged = process.PeakPagedMemorySize64;
            if (workingSet > peakWorkingSet)
            {
                peakWorkingSet = workingSet;
            }
            if (paged > peakPaged)
            {
                peakPaged = paged;
            }
        }
        catch (Win32Exception)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    /// <summary>
    /// Linux 存活期 VmHWM 采样：读 /proc/pid/status，与已累计值取较大者。失败静默忽略。
    /// 非 Linux 为空操作。
    /// </summary>
    internal static void SampleVmHwm(int pid, ref long peakRssBytes)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        long? vmhwm = UnixRUsage.TryReadVmHwm(pid);
        if (vmhwm is long value && value > peakRssBytes)
        {
            peakRssBytes = value;
        }
    }

    /// <summary>
    /// 组合资源快照（纯函数，零 P/Invoke）：非 Windows 首行短路返回 null；峰值内存取调用方在存活期
    /// 经 <see cref="SamplePeak"/> 轮询所得（退出后无法再读，故为真峰值的下界），CPU 时间在进程退出后读取（可靠）。
    /// CPU 读取包 try/catch，任何异常降级为 0——计时主流程永不因资源采集失败而中断。
    /// 调用时机须在进程退出后、Dispose 前（CPU 读取耗时不得混入挂钟时间）。
    /// </summary>
    internal static ResourceSnapshot? TryCapture(Process process, long peakWorkingSetBytes, long peakPagedMemoryBytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        double userMs = 0;
        double privilegedMs = 0;
        double totalMs = 0;
        try
        {
            // total 与 user/privileged 各自独立三位取整，因此 total_cpu_ms 与两者之和可能相差 ±0.001ms
            // （取整尾差，非计算错误）；三者均直读 OS 计数，不做加减推导
            userMs = Math.Round(process.UserProcessorTime.TotalMilliseconds, 3);
            privilegedMs = Math.Round(process.PrivilegedProcessorTime.TotalMilliseconds, 3);
            totalMs = Math.Round(process.TotalProcessorTime.TotalMilliseconds, 3);
        }
        catch (Win32Exception)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (NotSupportedException)
        {
        }
        return new ResourceSnapshot(peakWorkingSetBytes, peakPagedMemoryBytes, userMs, privilegedMs, totalMs);
    }

    /// <summary>
    /// 多轮资源聚合（纯函数，便于单测）：CPU 时间取各轮平均值（三位小数），峰值类指标取各轮最大值——
    /// Windows 为 PeakWorkingSet/PeakPaged，Unix 为 MaxRss（高水位原值，跨轮取 max 即全局最大）；
    /// Unix 的缺页与上下文切换是每轮独立差值（非单调量），故与 CPU 同取平均，语义为“典型单轮用量”。
    /// 平台按数据驱动判定（任一项含 Unix 字段即走 Unix 聚合），忽略 null 项；全部为 null（未采集或不支持的平台）时返回 null。
    /// </summary>
    internal static ResourceSnapshot? Aggregate(IEnumerable<ResourceSnapshot?> snapshots)
    {
        List<ResourceSnapshot> present = [.. snapshots.Where(s => s is not null).Select(s => s!)];
        if (present.Count == 0)
        {
            return null;
        }
        if (present.Any(s => s.IsUnix))
        {
            // Unix 路径：max rss 只对已知（非 null）逐轮值取最大；CPU/缺页/上下文切换取平均
            long[] knownRss = [.. present.Where(s => s.MaxRssBytes is not null).Select(s => s.MaxRssBytes!.Value)];
            return new ResourceSnapshot(
                PeakWorkingSetBytes: 0,
                PeakPagedMemoryBytes: 0,
                UserCpuMs: Math.Round(present.Average(s => s.UserCpuMs), 3),
                PrivilegedCpuMs: Math.Round(present.Average(s => s.PrivilegedCpuMs), 3),
                TotalCpuMs: Math.Round(present.Average(s => s.TotalCpuMs), 3),
                MaxRssBytes: knownRss.Length == 0 ? null : knownRss.Max(),
                MinorPageFaults: (long)Math.Round(present.Average(s => s.MinorPageFaults ?? 0)),
                MajorPageFaults: (long)Math.Round(present.Average(s => s.MajorPageFaults ?? 0)),
                VoluntaryContextSwitches: (long)Math.Round(present.Average(s => s.VoluntaryContextSwitches ?? 0)),
                InvoluntaryContextSwitches: (long)Math.Round(present.Average(s => s.InvoluntaryContextSwitches ?? 0)));
        }
        return new ResourceSnapshot(
            present.Max(s => s.PeakWorkingSetBytes),
            present.Max(s => s.PeakPagedMemoryBytes),
            Math.Round(present.Average(s => s.UserCpuMs), 3),
            Math.Round(present.Average(s => s.PrivilegedCpuMs), 3),
            Math.Round(present.Average(s => s.TotalCpuMs), 3));
    }
}
