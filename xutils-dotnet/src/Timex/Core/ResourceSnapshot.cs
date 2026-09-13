using System.ComponentModel;
using System.Diagnostics;

namespace Timex;

/// <summary>
/// 被计时命令的资源用量快照（conventions §3.1：人类轨与机器轨同源）。
/// v0.2 仅 Windows 完整采集（零 P/Invoke），且分两阶段：峰值内存在进程存活期由 <see cref="SamplePeak"/> 轮询采样
/// （.NET 在进程退出后会关闭内存查询句柄，PeakWorkingSet64 届时抛 InvalidOperationException 无法读取），
/// CPU 时间则在退出后由 <see cref="TryCapture"/> 读取（GetProcessTimes 作用于已退出进程句柄，可靠）。
/// OS 内部维护真实峰值且单调不减，故最后一次存活期采样≈最终峰值：采样与真实退出之间存在 ≤ 轮询间隔的盲区，
/// 报告值恒为真峰值的下界（绝不高估，但存活期极短的命令可能低报）。其它平台一律降级为 null（待 v0.3 getrusage/wait4 spike）。
/// CPU 时间单位为毫秒，保留三位小数。
/// </summary>
/// <param name="PeakWorkingSetBytes">峰值工作集（物理内存）字节数。</param>
/// <param name="PeakPagedMemoryBytes">峰值分页内存字节数。</param>
/// <param name="UserCpuMs">用户态 CPU 时间（毫秒）。</param>
/// <param name="PrivilegedCpuMs">内核态 CPU 时间（毫秒）。</param>
/// <param name="TotalCpuMs">总 CPU 时间（毫秒）= 用户态 + 内核态。</param>
internal sealed record ResourceSnapshot(
    long PeakWorkingSetBytes,
    long PeakPagedMemoryBytes,
    double UserCpuMs,
    double PrivilegedCpuMs,
    double TotalCpuMs)
{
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
    /// 多轮资源聚合（纯函数，便于单测）：峰值内存取各轮最大值，CPU 时间取各轮平均值（三位小数）。
    /// 忽略 null 项；全部为 null（未采集或非 Windows）时返回 null。
    /// </summary>
    internal static ResourceSnapshot? Aggregate(IEnumerable<ResourceSnapshot?> snapshots)
    {
        List<ResourceSnapshot> present = [.. snapshots.Where(s => s is not null).Select(s => s!)];
        if (present.Count == 0)
        {
            return null;
        }
        return new ResourceSnapshot(
            present.Max(s => s.PeakWorkingSetBytes),
            present.Max(s => s.PeakPagedMemoryBytes),
            Math.Round(present.Average(s => s.UserCpuMs), 3),
            Math.Round(present.Average(s => s.PrivilegedCpuMs), 3),
            Math.Round(present.Average(s => s.TotalCpuMs), 3));
    }
}
