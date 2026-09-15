using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Timex;

/// <summary>
/// Unix（Linux/macOS）资源采集：<c>getrusage(RUSAGE_CHILDREN)</c> 差值法。
/// 不替换 .NET 的 wait 路径——POSIX 保证 wait 系调用返回前，被收割子进程的 rusage 已折入父进程的
/// RUSAGE_CHILDREN 累计量，故在 <c>WaitForExitAsync</c> 前后各取一次快照，差值即为该子进程的资源用量。
/// ru_maxrss 是高水位标记（不可差值），逐轮取 after 原值——语义为“截至该轮的跨轮最大值”，
/// 故 <see cref="ResourceSnapshot.Aggregate"/> 取 max 仍正确。
/// 任何采集失败（符号缺失、调用返回非 0、差值不合理）一律降级为 null，等同 v0.2 的非 Windows 行为：
/// 计时主流程、结果数据与退出码永不受资源采集影响。
/// 类级不加 <see cref="SupportedOSPlatformAttribute"/>：<see cref="RUsage"/> 与 <see cref="TryBuildDelta"/>
/// 是纯函数（不触系统调用），可在任意平台被单测调用；平台限制只落在真正发起 P/Invoke 的 <see cref="Capture"/> 上。
/// 隐含前提：timex 逐轮串行执行被计时命令，两次快照之间不会有其它子进程被收割（差值不会串轮）；
/// 且运行在 LP64 平台（见 <see cref="AbiSupported"/>，32 位系统上 struct rusage 字段错位，直接不采集）。
/// </summary>
internal static partial class UnixRUsage
{
    /// <summary>
    /// getrusage 的 who 取值：已终止并被等待的子进程累计量（POSIX 定义为 -1；
    /// 注意 1 在 Linux 上是 RUSAGE_THREAD——返回调用线程自身用量，macOS 上则不被识别返回 EINVAL）。
    /// </summary>
    private const int RUSAGE_CHILDREN = -1;

    /// <summary>struct rusage 布局仅在 LP64（long = 8 字节）下与 18×long 映射一致；32 位系统（如 linux-arm）字段错位，不采集。</summary>
    private static bool AbiSupported => IntPtr.Size == 8;

    /// <summary>
    /// <c>struct rusage</c> 的 blittable 映射：Linux x86_64 与 macOS arm64/x86_64 布局相同（144 字节 = 18 个 8 字节槽）。
    /// macOS 的 <c>timeval.tv_usec</c> 为 int32 + 4 字节填充（整体仍占 8 字节），以 long 读取时把填充位带进高位，
    /// 故换算毫秒时统一按低 32 位截断（Linux 的 tv_usec 为 long 且值域 [0, 999999]，截断无损）。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RUsage
    {
        public long UtimeSec, UtimeUSec;   // ru_utime：用户态 CPU 时间
        public long StimeSec, StimeUSec;   // ru_stime：内核态 CPU 时间
        public long MaxRss;                // ru_maxrss：最大常驻集（Linux 单位 KB，macOS 单位字节）
        public long IxRss, IdRss, IsRss;   // 共享/数据/栈常驻（Linux 不维护，恒 0）
        public long MinFlt, MajFlt;        // 软/硬缺页次数
        public long NSwap;                 // 换出次数（Linux 不维护，恒 0）
        public long InBlock, OuBlock;      // 块设备输入/输出次数
        public long MsgSnd, MsgRcv;        // IPC 消息收发（Linux 不维护，恒 0）
        public long NSignals;              // 收到的信号数（Linux 不维护，恒 0）
        public long NvCsw, NvIvCsw;        // 自愿/非自愿上下文切换次数
    }

    /// <summary>
    /// 捕获当前 RUSAGE_CHILDREN 快照；失败返回 null（调用方降级为“未采集”）。
    /// 库名沿用仓库既有先例 <c>"libc"</c>（macOS 由运行时映射到 libSystem，同 Pathx/Core/PathPhysical 的 stat 声明）。
    /// </summary>
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    internal static RUsage? Capture()
    {
        // 32 位平台 struct rusage 布局失配（见 AbiSupported）：直接降级为 null，等同“未采集”
        if (!AbiSupported)
        {
            return null;
        }
        try
        {
            // 返回非 0 即 errno 已置位（参数非法等）：不细分原因，一律降级
            return GetRUsage(RUSAGE_CHILDREN, out RUsage usage) == 0 ? usage : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// 由前后快照求子进程资源用量（纯函数，便于单测）：CPU 时间与缺页/上下文切换取差值，
    /// ru_maxrss 取 after 原值（高水位不可差值），并按平台归一化为字节（Linux KB → ×1024，macOS 原值）。
    /// 任一快照缺失、差值为负或 maxrss 非正（采集异常/串轮）时返回 null——降级等同 v0.2 行为。
    /// Windows 专属的峰值工作集/分页字段在 Unix 无对应量，恒为 0（消费方按 <see cref="ResourceSnapshot.MaxRssBytes"/> 是否为 null 判平台）。
    /// </summary>
    internal static ResourceSnapshot? TryBuildDelta(RUsage? before, RUsage? after)
    {
        if (before is null || after is null)
        {
            return null;
        }
        RUsage b = before.Value;
        RUsage a = after.Value;

        double utimeMs = Math.Round(TimevalToMs(a.UtimeSec, a.UtimeUSec) - TimevalToMs(b.UtimeSec, b.UtimeUSec), 3);
        double stimeMs = Math.Round(TimevalToMs(a.StimeSec, a.StimeUSec) - TimevalToMs(b.StimeSec, b.StimeUSec), 3);
        long minflt = a.MinFlt - b.MinFlt;
        long majflt = a.MajFlt - b.MajFlt;
        long nvcsw = a.NvCsw - b.NvCsw;
        long nivcsw = a.NvIvCsw - b.NvIvCsw;
        // ru_maxrss 单位归一化：macOS 已为字节，Linux 为 KB
        long maxRssBytes = OperatingSystem.IsMacOS() ? a.MaxRss : a.MaxRss * 1024;

        // 合理性校验：RUSAGE_CHILDREN 单调不减，任何负差值说明快照失序或有其它子进程串入；
        // maxrss 非正说明读到的结构体无效（布局不符或采集失败）
        if (utimeMs < 0 || stimeMs < 0 || minflt < 0 || majflt < 0 || nvcsw < 0 || nivcsw < 0 || maxRssBytes <= 0)
        {
            return null;
        }

        return new ResourceSnapshot(
            PeakWorkingSetBytes: 0,
            PeakPagedMemoryBytes: 0,
            UserCpuMs: utimeMs,
            PrivilegedCpuMs: stimeMs,
            TotalCpuMs: Math.Round(utimeMs + stimeMs, 3),
            MaxRssBytes: maxRssBytes,
            MinorPageFaults: minflt,
            MajorPageFaults: majflt,
            VoluntaryContextSwitches: nvcsw,
            InvoluntaryContextSwitches: nivcsw);
    }

    /// <summary>timeval → 毫秒：usec 按 int32 截断，规避 macOS 填充位污染（见 <see cref="RUsage"/>）。</summary>
    private static double TimevalToMs(long sec, long usec) => sec * 1000.0 + (int)usec / 1000.0;

    [LibraryImport("libc", EntryPoint = "getrusage")]
    private static partial int GetRUsage(int who, out RUsage usage);
}
