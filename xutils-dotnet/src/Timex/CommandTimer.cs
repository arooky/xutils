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
    /// 执行单轮并计时：Stopwatch 包裹 Process.Start() 与 WaitForExitAsync()，
    /// 因此耗时含进程创建开销（与用户在 shell 中感知的时间一致）。
    /// 超时（--timeout）触发时终止整个进程树并抛 <see cref="TimexException.Timeout"/>（退出码 124）。
    /// </summary>
    /// <param name="runIndex">轮次序号（1 起）；预热轮次传 0，其结果不纳入统计。</param>
    internal static async Task<RunTiming> ExecuteOnceAsync(
        string fileName, string[] args, TimeSpan? timeout, int runIndex, CancellationToken ct)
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

        try
        {
            await process.WaitForExitAsync(effective);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            // 外部取消（Ctrl+C）交由上层处理；否则为超时
            ct.ThrowIfCancellationRequested();
            throw TimexException.Timeout(fileName, timeout!.Value);
        }
        stopwatch.Stop();
        // 毫秒保留三位小数：避免机器轨输出十余位无意义精度
        return new RunTiming(runIndex, Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3), process.ExitCode);
    }

    /// <summary>
    /// 执行“预热轮 + 计时轮”：预热轮照常执行（含超时约束）但不纳入 Timings，
    /// 计时轮按序收集后交 <see cref="ComputeStatistics"/> 汇总。
    /// </summary>
    internal static async Task<TimexResult> ExecuteAsync(
        string fileName, string[] args, int runs, int warmup,
        TimeSpan? timeout, CancellationToken ct)
    {
        for (int i = 0; i < warmup; i++)
        {
            await ExecuteOnceAsync(fileName, args, timeout, runIndex: 0, ct);
        }
        var timings = new List<RunTiming>(runs);
        for (int i = 0; i < runs; i++)
        {
            timings.Add(await ExecuteOnceAsync(fileName, args, timeout, runIndex: i + 1, ct));
        }
        return new TimexResult(FormatCommand(fileName, args), runs, warmup, timings, ComputeStatistics(timings));
    }

    /// <summary>
    /// 统计计算（纯函数）：min/max/total 流式求得，median 对副本排序后取中位
    /// （偶数轮次取中间两值平均）。汇总值同样保留三位小数，与逐轮耗时的精度一致，
    /// 避免除法引入浮点尾差污染机器轨。空输入返回全 0 摘要。
    /// </summary>
    internal static TimingStatistics ComputeStatistics(IReadOnlyList<RunTiming> timings)
    {
        if (timings.Count == 0)
        {
            return new TimingStatistics(0, 0, 0, 0, 0, 0);
        }
        double min = double.MaxValue;
        double max = double.MinValue;
        double total = 0;
        double[] sorted = new double[timings.Count];
        for (int i = 0; i < timings.Count; i++)
        {
            double value = timings[i].DurationMs;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            total += value;
            sorted[i] = value;
        }
        Array.Sort(sorted);
        int middle = sorted.Length / 2;
        double median = sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2;
        return new TimingStatistics(
            timings.Count, min, max,
            AvgMs: Math.Round(total / timings.Count, 3),
            MedianMs: Math.Round(median, 3),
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
