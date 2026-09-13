using System.ComponentModel;
using System.Diagnostics;

namespace Timex;

/// <summary>
/// 命令计时的执行骨架：进程启动 + 挂钟计时 + 超时终止；统计计算为纯函数（便于单测）。
/// 被计时命令的 stdout/stderr 直接继承 timex 的句柄（不重定向、不缓冲），保证被计时命令自身的
/// 输出行为与直接调用一致（conventions §3.1：timex 自身的结果数据仍走 stdout）。
/// </summary>
internal static class CommandTimer
{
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
    /// </summary>
    /// <param name="runIndex">轮次序号（1 起）；预热轮次传 0，其结果不纳入统计。</param>
    /// <param name="collectResources">是否采集资源快照（仅 Windows 生效，其它平台为 null）。</param>
    internal static async Task<RunTiming> ExecuteOnceAsync(
        string fileName, string[] args, TimeSpan? timeout, int runIndex, CancellationToken ct,
        bool collectResources = false)
    {
        var startInfo = new ProcessStartInfo(fileName) { UseShellExecute = false };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        // 超时轮：与外部取消令牌联动，两者任一触发都走同一终止路径
        using CancellationTokenSource? timeoutSource = timeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource?.CancelAfter(timeout!.Value);
        CancellationToken effective = timeoutSource?.Token ?? ct;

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

        // 资源采集仅 Windows 生效：需在进程存活期轮询采样峰值内存（退出后 .NET 关闭查询句柄不可读，见 ResourceSnapshot）
        bool captureResources = collectResources && OperatingSystem.IsWindows();
        long peakWorkingSet = 0;
        long peakPaged = 0;
        try
        {
            if (captureResources)
            {
                // 轮询等待：进程存活期间采样峰值内存，间隔从 1ms 指数退避至上限（早期密集捕获短命命令，
                // 后期退避降低长命命令开销）；OS 内部维护真实峰值，WaitForExit(interval) 在退出时立即返回，不损计时精度。
                int pollInterval = 1;
                // 进入轮询前先查一次取消：令牌若在进程启动前就已被取消（Ctrl+C 竞态），立即走终止路径，
                // 不必白等首个 pollInterval（与非资源路径对齐）；循环内的检查紧随 WaitForExit，
                // 而 WaitForExit(interval) 本身不可中断，故稳态检测延迟仍由 pollInterval（≤上限）界定。
                effective.ThrowIfCancellationRequested();
                ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
                while (!process.WaitForExit(pollInterval))
                {
                    effective.ThrowIfCancellationRequested();
                    ResourceSnapshot.SamplePeak(process, ref peakWorkingSet, ref peakPaged);
                    pollInterval = Math.Min(pollInterval * 2, ResourcePollMaxIntervalMs);
                }
            }
            else
            {
                await process.WaitForExitAsync(effective);
            }
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            // 外部取消（Ctrl+C）交由上层处理；否则为超时
            ct.ThrowIfCancellationRequested();
            throw TimexException.Timeout(fileName, timeout!.Value);
        }
        stopwatch.Stop();
        // 资源采集在停表之后、进程 Dispose 之前：CPU 读取耗时不混入挂钟时间（conventions §3.1）
        ResourceSnapshot? resources = captureResources
            ? ResourceSnapshot.TryCapture(process, peakWorkingSet, peakPaged)
            : null;
        // 毫秒保留三位小数：避免机器轨输出十余位无意义精度
        return new RunTiming(runIndex, Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3), process.ExitCode, resources);
    }

    /// <summary>
    /// 执行“预热轮 + 计时轮”：预热轮照常执行（含超时约束）但不纳入 Timings，也不采集资源
    /// （其结果本就被丢弃，省去被丢弃的存活期轮询开销，也不影响计时轮的采集），
    /// 计时轮按序收集后交 <see cref="ComputeStatistics"/> 汇总。
    /// </summary>
    internal static async Task<TimexResult> ExecuteAsync(
        string fileName, string[] args, int runs, int warmup,
        TimeSpan? timeout, CancellationToken ct, bool collectResources = false,
        Action<RunTiming>? onRunCompleted = null)
    {
        for (int i = 0; i < warmup; i++)
        {
            await ExecuteOnceAsync(fileName, args, timeout, runIndex: 0, ct, collectResources: false);
        }
        var timings = new List<RunTiming>(runs);
        for (int i = 0; i < runs; i++)
        {
            RunTiming timing = await ExecuteOnceAsync(fileName, args, timeout, runIndex: i + 1, ct, collectResources);
            timings.Add(timing);
            // 每轮结束回调（供 -vv 实时资源诊断等）：Core 不做 I/O，仅将本轮结果回传给调用方
            onRunCompleted?.Invoke(timing);
        }
        // 顶层资源聚合（peak 取 max、CPU 取 avg）；未采集或全为 null 时聚合为 null（schema 形状稳定）
        ResourceSnapshot? aggregate = ResourceSnapshot.Aggregate(timings.Select(t => t.Resources));
        return new TimexResult(FormatCommand(fileName, args), runs, warmup, timings, ComputeStatistics(timings), aggregate);
    }

    /// <summary>
    /// 统计计算（纯函数）：min/max/total 流式求得，median 对副本排序后取中位
    /// （偶数轮次取中间两值平均），stddev 以 Welford 在线算法在同一遍循环中累积
    /// （数值稳定，避免“平方和 − 均值平方”的灾难性抵消）。汇总值同样保留三位小数，
    /// 与逐轮耗时的精度一致，避免除法引入浮点尾差污染机器轨。空输入返回全 0 摘要。
    /// </summary>
    internal static TimingStatistics ComputeStatistics(IReadOnlyList<RunTiming> timings)
    {
        if (timings.Count == 0)
        {
            return new TimingStatistics(0, 0, 0, 0, 0, 0, 0);
        }
        double min = double.MaxValue;
        double max = double.MinValue;
        double total = 0;
        double[] sorted = new double[timings.Count];
        // Welford 在线算法：mean 为运行均值，m2 为运行平方差（Σ(xᵢ−mean)²）
        double mean = 0;
        double m2 = 0;
        for (int i = 0; i < timings.Count; i++)
        {
            double value = timings[i].DurationMs;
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
        double stddev = timings.Count < 2 ? 0 : Math.Sqrt(m2 / (timings.Count - 1));
        return new TimingStatistics(
            timings.Count, min, max,
            AvgMs: Math.Round(total / timings.Count, 3),
            MedianMs: Math.Round(median, 3),
            StddevMs: Math.Round(stddev, 3),
            TotalMs: Math.Round(total, 3));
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
}
