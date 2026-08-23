using System.Text;

namespace Timex;

/// <summary>单轮计时结果（JSON schema：run, duration_ms, exit_code）。run 为 1 起的轮次序号。</summary>
internal sealed record RunTiming(int Run, double DurationMs, int ExitCode);

/// <summary>
/// 计时轮次的统计摘要（JSON schema：count, min_ms, max_ms, avg_ms, median_ms, total_ms）。
/// 仅统计计时轮次，预热轮次不参与。
/// </summary>
internal sealed record TimingStatistics(
    int Count, double MinMs, double MaxMs,
    double AvgMs, double MedianMs, double TotalMs);

/// <summary>
/// timex 的 result（JSON schema：command, runs, warmup_runs, timings[], statistics）。
/// 人类轨与机器轨共用该数据模型（conventions §3.1：禁止两套逻辑）。
/// </summary>
internal sealed record TimexResult(
    string Command, int Runs, int WarmupRuns,
    IReadOnlyList<RunTiming> Timings, TimingStatistics Statistics)
{
    /// <summary>
    /// 人类轨报告：单轮时为紧凑三行（命令 / 耗时 / 退出码），多轮时为逐轮表格 + 统计摘要。
    /// 颜色仅用于段标题与非 0 退出码的强调，无色时信息不丢失（conventions §3.3）。
    /// </summary>
    internal string ToHumanBlock(bool color)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("Command:", color)} {Command}\n");
        if (Timings.Count <= 1)
        {
            // 单轮：无需表格与统计摘要
            RunTiming? only = Timings.Count == 1 ? Timings[0] : null;
            sb.Append($"{Label("Duration:", color)} {FormatMs(only?.DurationMs ?? 0)} ms\n");
            sb.Append($"{Label("Exit code:", color)} {ExitCodeText(only?.ExitCode ?? 0, color)}\n");
            if (WarmupRuns > 0)
            {
                sb.Append($"{Label("Warmup:", color)} {WarmupRuns}\n");
            }
            return sb.ToString().TrimEnd('\n');
        }

        string warmupNote = WarmupRuns > 0 ? $" (warmup {WarmupRuns})" : "";
        sb.Append($"{Label("Runs:", color)} {Runs}{warmupNote}\n\n");
        // 耗时列按最长数值右对齐，逐轮展示退出码（非 0 轮次不影响 timex 自身退出码）
        int width = Timings.Max(t => FormatMs(t.DurationMs).Length);
        sb.Append($"{Label("Timings:", color)}\n");
        foreach (RunTiming timing in Timings)
        {
            sb.Append($"  [{timing.Run:00}] {FormatMs(timing.DurationMs).PadLeft(width)} ms  exit {ExitCodeText(timing.ExitCode, color)}\n");
        }

        sb.Append($"\n{Label("Summary:", color)}\n");
        foreach ((string Name, double Value) row in new[]
        {
            ("min", Statistics.MinMs),
            ("max", Statistics.MaxMs),
            ("avg", Statistics.AvgMs),
            ("median", Statistics.MedianMs),
            ("total", Statistics.TotalMs),
        })
        {
            sb.Append($"  {row.Name.PadRight(8)}{FormatMs(row.Value).PadLeft(width)} ms\n");
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>-q 形态：只输出平均耗时的毫秒数（便于 <c>$(timex -q -- cmd)</c> 直接参与计算）。</summary>
    internal string ToQuietLine() => $"{Statistics.AvgMs:F1}";

    /// <summary>耗时统一保留一位小数（毫秒），人类轨各列以此对齐。</summary>
    private static string FormatMs(double milliseconds) => $"{milliseconds:F1}";

    /// <summary>非 0 退出码以红色强调（无色时仍为数字本身）。</summary>
    private static string ExitCodeText(int exitCode, bool color)
        => color && exitCode != 0 ? $"\e[31m{exitCode}\e[0m" : exitCode.ToString();

    /// <summary>段标题/字段名：启用颜色时以 ANSI 青色呈现（自实现转义，不引第三方库）。</summary>
    private static string Label(string text, bool color) => color ? $"\e[36m{text}\e[0m" : text;
}
