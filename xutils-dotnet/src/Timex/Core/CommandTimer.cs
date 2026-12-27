using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Timex;

/// <summary>
/// 命令计时的执行骨架：进程启动 + 挂钟计时 + 超时终止；统计计算为纯函数（便于单测）。
/// 标准输入总是继承。文本计时默认继承两路输出，JSON 计时默认转发标准输出。
/// </summary>
internal static class CommandTimer
{
    /// <summary>当前正在等待的被计时进程。关闭控制台等无法继续跑托管代码的信号仍同步终止它。</summary>
    private static Process? _liveChild;

    private static readonly object _liveChildGate = new();

    /// <summary>Ctrl+C / Ctrl+Break。由计时线程观察后走既有终止路径，避免在控制台线程里 Kill 卡住。</summary>
    private static readonly CancellationTokenSource _consoleCancel = new();

    static CommandTimer()
    {
        // 吞掉 Ctrl+C 时必须同时取消令牌，否则进程会停在等待里。
        Console.CancelKeyPress += static (_, e) =>
        {
            e.Cancel = true;
            _consoleCancel.Cancel();
        };
        // Native AOT 上托管事件可能来不及跑。Windows 对 Ctrl+C/Break 返回已处理，让计时线程清理后以 1 退出。
        if (OperatingSystem.IsWindows())
        {
            InstallWindowsCtrlHandler();
        }
    }

    [SupportedOSPlatform("windows")]
    private static void InstallWindowsCtrlHandler() => WindowsCtrl.Install();

    [SupportedOSPlatform("windows")]
    private static class WindowsCtrl
    {
        internal static unsafe void Install() => SetConsoleCtrlHandler(&OnConsoleCtrl, true);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int OnConsoleCtrl(uint ctrlType)
        {
            _consoleCancel.Cancel();
            // 0 = CTRL_C_EVENT，1 = CTRL_BREAK_EVENT。返回已处理，避免运行时先拆掉本进程。
            if (ctrlType is 0 or 1)
            {
                return 1;
            }

            KillLiveChild();
            return 0;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static unsafe extern bool SetConsoleCtrlHandler(delegate* unmanaged[Stdcall]<uint, int> handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    }

    /// <summary>
    /// 资源采集轮询间隔上限（毫秒）：仅 --resources 且 Windows 时生效。轮询从 1ms 起指数退避至此上限：
    /// 早期密集采样以捕获短命命令的存活期峰值，后期退避以降低长命命令的采样开销
    /// （每次采样仅 Refresh + 两次属性读，微秒级；WaitForExit(interval) 在进程退出时立即返回，不损计时精度）。
    /// </summary>
    private const int ResourcePollMaxIntervalMs = 50;

    /// <summary>
    /// 执行单轮并计时：Stopwatch 包裹 Process.Start() 与 WaitForExitAsync()，
    /// 因此耗时含进程创建开销（与用户在 shell 中感知的时间一致）。
    /// 超时（--timeout）触发时终止整个进程树并抛 <see cref="TimexException.Timeout"/>（退出码 124）。
    /// 返回值的 <see cref="RunTiming.DurationMs"/> 已保留三位小数。
    /// </summary>
    /// <param name="runIndex">轮次序号（1 起）；预热轮次传 0，其结果不纳入统计。</param>
    /// <param name="collectResources">是否采集资源快照（Windows/Linux/macOS 生效，其余平台为 null）。</param>
    internal static async Task<RunTiming> ExecuteOnceAsync(
        string fileName, string[] args, TimeSpan? timeout, int runIndex, CancellationToken ct,
        bool collectResources = false)
    {
        MeasuredRun measured = await ExecuteOnceMeasuredAsync(
            fileName, args, timeout, runIndex, ct, collectResources);
        return measured.Timing;
    }

    /// <summary>
    /// 与 <see cref="ExecuteOnceAsync"/> 相同的单轮执行，额外保留未舍入毫秒供自动采样累计。
    /// 输出契约仍只使用已舍入的 <see cref="RunTiming.DurationMs"/>。
    /// </summary>
    internal static async Task<MeasuredRun> ExecuteOnceMeasuredAsync(
        string fileName, string[] args, TimeSpan? timeout, int runIndex, CancellationToken ct,
        bool collectResources = false, ChildOutput? childOutput = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = childOutput is not null,
            RedirectStandardError = childOutput?.RedirectError == true,
        };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        // 超时、调用方取消、控制台取消共用这一轮的等待令牌。控制台取消不算超时。
        using var activity = CancellationTokenSource.CreateLinkedTokenSource(ct, _consoleCancel.Token);
        using TimeoutScope? deadline = timeout is null ? null : new TimeoutScope(activity, timeout.Value);

        CancellationToken effective = activity.Token;

        // 资源采集平台闸门（三路分派）：Windows 需在进程存活期轮询采样峰值内存（退出后 .NET 关闭查询句柄不可读，见 ResourceSnapshot）；
        // Linux/macOS 走 getrusage(RUSAGE_CHILDREN) 差值法（POSIX 保证 wait 返回前 rusage 已折入，无需轮询，仍走普通 WaitForExitAsync）；
        // 其余平台降级为 null（等同 v0.2 行为）。
        bool windowsPolling = collectResources && OperatingSystem.IsWindows();
        bool linuxPolling = collectResources && OperatingSystem.IsLinux();
        bool unixCapture = collectResources && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
        long peakWorkingSet = 0;
        long peakPaged = 0;
        long linuxPeakRss = 0;
        // Unix 前快照在停表之前取：资源采集的 syscall 耗时不得混入挂钟时间（与停表后的 TryCapture/unixAfter 同理，设计文档 §9）。
        // RUSAGE_CHILDREN 只在收割子进程时变化，故在 Start 之前取基线与 Start 之后等价，且预热轮的贡献已落在基线内（不会串入本轮差值）。
        // 平台判定就地重写而非复用 unixCapture 布尔量：CA1416 不追踪布尔变量的平台语义。
        UnixRUsage.RUsage? unixBefore = null;
        if (collectResources && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            unixBefore = UnixRUsage.Capture();
        }

        // 准备参数及采集资源期间也可能收到取消。启动前按实际经过的时间再核对一次，
        // 即使计时任务尚未被调度，也不应在时限已到时尝试执行命令。
        ThrowIfCancelled(ct);
        if (deadline is { Expired: true })
        {
            throw TimexException.Timeout(fileName, deadline.Timeout);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND：命令名解析不到可执行文件
            throw e.NativeErrorCode is 2 or 3
                ? TimexException.CommandNotFound(fileName)
                : TimexException.CommandFailed(fileName, e.Message);
        }
        catch (FileNotFoundException)
        {
            throw TimexException.CommandNotFound(fileName);
        }
        catch (PlatformNotSupportedException e)
        {
            throw TimexException.CommandFailed(fileName, e.Message);
        }

        // 等待退出：Windows/Linux 资源采集走轮询分支（峰值只能在存活期读出），其余情形走 WaitForExitAsync。
        // 控制台取消处理函数与下面的 catch 共用同一终止方法；处理函数返回后进程仍会退出。
        Track(process);
        try
        {
            Task? drain = childOutput?.Drain(process, activity);
            if (windowsPolling || linuxPolling)
            {
                int pollInterval = 1;
                effective.ThrowIfCancellationRequested();
                if (windowsPolling)
                {
                    ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
                }
                else
                {
                    ResourceSnapshot.SampleVmHwm(process.Id, ref linuxPeakRss);
                }
                while (!process.WaitForExit(pollInterval))
                {
                    effective.ThrowIfCancellationRequested();
                    if (windowsPolling)
                    {
                        ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
                    }
                    else
                    {
                        ResourceSnapshot.SampleVmHwm(process.Id, ref linuxPeakRss);
                    }
                    pollInterval = Math.Min(pollInterval * 2, ResourcePollMaxIntervalMs);
                }
            }
            else
            {
                await process.WaitForExitAsync(effective);
            }
            if (drain is not null)
            {
                // 后台后代可能在直接子进程退出后仍持有写端，不能无限等待 EOF。
                try { await drain.WaitAsync(TimeSpan.FromSeconds(3), effective); }
                catch (TimeoutException)
                {
                    effective.ThrowIfCancellationRequested();
                    activity.Cancel();
                    throw TimexException.ChildOutputError();
                }
                effective.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            if (childOutput?.Failed == true) throw TimexException.ChildOutputError();
            // 调用方或控制台取消交由上层返回 1；只有到点的 --timeout 才是 124
            if (timeout is not null && !ct.IsCancellationRequested && !_consoleCancel.IsCancellationRequested)
            {
                throw TimexException.Timeout(fileName, timeout.Value);
            }

            throw;
        }
        finally
        {
            Untrack(process);
        }
        stopwatch.Stop();
        // Unix 后快照：WaitForExitAsync 返回即子进程已被收割，其 rusage 已折入 RUSAGE_CHILDREN。
        // 位于停表之后，与 Windows 的 TryCapture 同理：采集耗时不混入挂钟时间（conventions §3.1）。
        UnixRUsage.RUsage? unixAfter = null;
        if (collectResources && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            unixAfter = UnixRUsage.Capture();
        }
        // 资源快照构建（三路分派）：任一平台采集失败均为 null，不影响计时结果与退出码
        ResourceSnapshot? resources = windowsPolling
            ? ResourceSnapshot.TryCapture(process, peakWorkingSet, peakPaged)
            : unixCapture
                ? UnixRUsage.TryBuildDelta(unixBefore, unixAfter)
                : null;
        // Linux VmHWM 是该轮直接子进程高水位下界，覆盖 getrusage 累计水位（禁止把累计值宣传为该轮峰值）
        if (linuxPolling && resources is not null && linuxPeakRss > 0)
        {
            resources = resources with { MaxRssBytes = linuxPeakRss };
        }
        // 对外耗时保留三位小数；自动采样预算使用未舍入值，避免把已舍入的 duration_ms 再累加。
        double unroundedMs = stopwatch.Elapsed.TotalMilliseconds;
        return new MeasuredRun(
            new RunTiming(runIndex, Math.Round(unroundedMs, 3), process.ExitCode, resources),
            unroundedMs);
    }

    private static void ThrowIfCancelled(CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        _consoleCancel.Token.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 可替换的单轮执行器（测试注入确定性耗时）。生产路径为 <see cref="ExecuteOnceMeasuredAsync"/>。
    /// 参数：轮次序号、是否采集资源、取消令牌。
    /// </summary>
    internal delegate Task<MeasuredRun> RunInvoker(int runIndex, bool collectResources, CancellationToken cancellationToken);

    /// <summary>
    /// 执行“预热轮 + 计时轮”：预热轮照常执行（含超时约束）但不纳入 Timings，也不采集资源
    /// （其结果本就被丢弃，省去被丢弃的存活期轮询开销，也不影响计时轮的采集），
    /// 计时轮按序收集后交 <see cref="ComputeStatistics"/> 汇总。
    /// <paramref name="sampling"/> 非 null 时忽略 <paramref name="runs"/>，按未舍入累计或轮次上限停止。
    /// </summary>
    internal static async Task<TimexResult> ExecuteAsync(
        string fileName, string[] args, int runs, int warmup,
        TimeSpan? timeout, CancellationToken ct, bool collectResources = false,
        Action<RunTiming>? onRunCompleted = null,
        EnvironmentDto? environment = null,
        bool excludeFailures = false,
        SamplingBudget? sampling = null,
        RunInvoker? run = null, ChildOutput? childOutput = null)
    {
        Task<MeasuredRun> Invoke(int runIndex, bool collect)
        {
            ThrowIfCancelled(ct);
            return run is null
                ? ExecuteOnceMeasuredAsync(fileName, args, timeout, runIndex, ct, collect, childOutput)
                : run(runIndex, collect, ct);
        }

        for (int i = 0; i < warmup; i++)
        {
            await Invoke(0, collect: false);
        }

        // 按实际完成轮数增长；不能因很大的合法请求在首轮超时/取消前预分配整批数组。
        int capacity = Math.Min(sampling?.MaxRuns ?? runs, 256);
        var timings = new List<RunTiming>(capacity);
        double elapsedUnrounded = 0;
        SamplingSummary? samplingSummary = null;
        if (sampling is null)
        {
            for (int i = 0; i < runs; i++)
            {
                MeasuredRun measured = await Invoke(i + 1, collectResources);
                timings.Add(measured.Timing);
                onRunCompleted?.Invoke(measured.Timing);
            }
        }
        else
        {
            string? stopReason = null;
            for (int i = 0; i < sampling.MaxRuns; i++)
            {
                MeasuredRun measured = await Invoke(i + 1, collectResources);
                timings.Add(measured.Timing);
                onRunCompleted?.Invoke(measured.Timing);
                // 预算只加未舍入毫秒，不用已经保留三位小数的 DurationMs
                elapsedUnrounded += measured.UnroundedMilliseconds;
                SamplingDecision decision = SamplingPolicy.Decide(
                    elapsedUnrounded, timings.Count, sampling.MinTimeMs, sampling.MaxRuns);
                if (decision.Stop)
                {
                    stopReason = decision.Reason;
                    break;
                }
            }

            samplingSummary = SamplingPolicy.Summarize(
                sampling, elapsedUnrounded, stopReason ?? SamplingPolicy.StopMaxRuns);
        }

        // 顶层资源聚合（peak 取 max、CPU 取 avg）；未采集或全为 null 时聚合为 null（schema 形状稳定）
        ResourceSnapshot? aggregate = ResourceSnapshot.Aggregate(timings.Select(t => t.Resources));
        int reportedRuns = sampling is null ? runs : timings.Count;
        return new TimexResult(
            FormatCommand(fileName, args), reportedRuns, warmup, timings,
            ComputeStatistics(timings, excludeFailures), aggregate, environment, samplingSummary, childOutput?.Mode ?? "inherit");
    }

    /// <summary>
    /// 统计计算（纯函数）：min/max/total 流式求得，median 对副本排序后取中位
    /// （偶数轮次取中间两值平均），stddev 以 Welford 在线算法在同一遍循环中累积
    /// （数值稳定，避免“平方和 − 均值平方”的灾难性抵消）。p95/p99 在排序副本上以线性插值求得
    /// （样本不足 20 时为 null）。汇总值同样保留三位小数，
    /// 与逐轮耗时的精度一致，避免除法引入浮点尾差污染机器轨。空集总耗时为 0，其他耗时统计量为 null。
    /// </summary>
    internal static TimingStatistics ComputeStatistics(IReadOnlyList<RunTiming> timings, bool excludeFailures = false)
    {
        int nonzero = timings.Count(t => t.ExitCode != 0);
        IReadOnlyList<RunTiming> forStats = excludeFailures
            ? [.. timings.Where(t => t.ExitCode == 0)]
            : timings;
        if (forStats.Count == 0)
        {
            return new TimingStatistics(0, null, null, null, null, null, 0, NonzeroRuns: nonzero);
        }
        double min = double.MaxValue;
        double max = double.MinValue;
        double total = 0;
        double[] sorted = new double[forStats.Count];
        // Welford 在线算法：mean 为运行均值，m2 为运行平方差（Σ(xᵢ−mean)²）
        double mean = 0;
        double m2 = 0;
        for (int i = 0; i < forStats.Count; i++)
        {
            double value = forStats[i].DurationMs;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            total += value;
            sorted[i] = value;

            int n = i + 1;
            double delta = value - mean;
            mean += delta / n;
            m2 += delta * (value - mean);
        }
        Array.Sort(sorted);
        int middle = sorted.Length / 2;
        double median = sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2;
        // 样本标准差（N-1 无偏估计）；不足 2 个样本时方差无定义，按 0 呈现
        double stddev = forStats.Count < 2 ? 0 : Math.Sqrt(m2 / (forStats.Count - 1));
        // 百分位数（线性插值）：样本不足 20 时为 null（统计意义不足）
        double? p95 = Percentile(sorted, 0.95);
        double? p99 = Percentile(sorted, 0.99);
        return new TimingStatistics(
            forStats.Count, min, max,
            AvgMs: Math.Round(total / forStats.Count, 3),
            MedianMs: Math.Round(median, 3),
            StddevMs: Math.Round(stddev, 3),
            TotalMs: Math.Round(total, 3),
            P95Ms: p95,
            P99Ms: p99,
            NonzeroRuns: nonzero);
    }

    /// <summary>result.command 的呈现：含空白的 token 加引号，便于复制回 shell 复现。</summary>
    internal static string FormatCommand(string fileName, string[] args)
        => string.Join(' ', new[] { fileName }.Concat(args).Select(Quote));

    private static string Quote(string token)
        => token.Length == 0 || token.AsSpan().ContainsAny(' ', '\t') ? $"\"{token}\"" : token;

    /// <summary>
    /// 超时终止：连带子进程一并杀死（被计时命令常为 shell/构建器，只杀父进程会留下孤儿）。
    /// 进程已退出或句柄失效属于竞态常态，忽略即可。
    /// </summary>
    private static void Track(Process process)
    {
        lock (_liveChildGate)
        {
            _liveChild = process;
        }
    }

    private static void Untrack(Process process)
    {
        lock (_liveChildGate)
        {
            if (ReferenceEquals(_liveChild, process))
            {
                _liveChild = null;
            }
        }
    }

    /// <summary>控制台取消线程调用：不持锁等待，避免和计时线程互相卡住。</summary>
    private static void KillLiveChild()
    {
        Process? process;
        lock (_liveChildGate)
        {
            process = _liveChild;
        }

        if (process is not null)
        {
            KillProcessTree(process);
        }
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            // 等待终止落定，避免后续轮次与残留进程竞争资源
            process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
            // 进程已退出
        }
        catch (Win32Exception)
        {
            // 终止失败（权限或已消失）
        }
        catch (NotSupportedException)
        {
            // 远程进程不支持进程树终止
        }
    }

    /// <summary>线性插值百分位数（与 numpy/hyperfine 默认一致）；样本不足 20 时返回 null（统计意义不足）。</summary>
    private static double? Percentile(double[] sorted, double p)
    {
        if (sorted.Length < 20) return null;
        double rank = p * (sorted.Length - 1);
        int lower = (int)Math.Floor(rank);
        double frac = rank - lower;
        // lower+1 不越界：rank ≤ 0.99*(n-1) < n-1，故 lower ≤ n-2
        return Math.Round(sorted[lower] + frac * (sorted[lower + 1] - sorted[lower]), 3);
    }
}
