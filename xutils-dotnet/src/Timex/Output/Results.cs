using System.Text;
using System.Text.Json.Serialization;

namespace Timex;

/// <summary>单轮计时结果（JSON schema：run, duration_ms, exit_code, resources）。run 为 1 起的轮次序号；resources 为可空资源快照（未开 --resources 或平台不支持采集时为 null）。</summary>
internal sealed record RunTiming(int Run, double DurationMs, int ExitCode, ResourceSnapshot? Resources = null);

/// <summary>
/// 单轮测量的内部结果。<see cref="RunTiming.DurationMs"/> 已按输出契约保留三位小数；
/// <see cref="UnroundedMilliseconds"/> 只用于自动采样的累计预算，不进入 JSON。
/// </summary>
internal readonly record struct MeasuredRun(RunTiming Timing, double UnroundedMilliseconds);

/// <summary>
/// 自动采样摘要（JSON：min_time_ms, max_runs, elapsed_ms, target_met, stop_reason）。
/// 未开启时不出现在结果里。elapsed 是未舍入累计再保留三位小数，不是 statistics.total_ms。
/// </summary>
internal sealed record SamplingSummary(
    double MinTimeMs,
    int MaxRuns,
    double ElapsedMs,
    bool TargetMet,
    string StopReason);

/// <summary>
/// 计时轮次的统计摘要（JSON schema：count, min_ms, max_ms, avg_ms, median_ms, stddev_ms, total_ms, p95_ms, p99_ms）。
/// 仅统计计时轮次，预热轮次不参与。stddev_ms 为样本标准差（N-1 无偏估计，单个样本时为 0，空集时为 null）。
/// p95_ms/p99_ms 为线性插值百分位数，样本不足 20 时为 null（统计意义不足）。
/// </summary>
internal sealed record TimingStatistics(
    int Count, double? MinMs, double? MaxMs,
    double? AvgMs, double? MedianMs, double? StddevMs, double TotalMs,
    double? P95Ms = null, double? P99Ms = null, int NonzeroRuns = 0);

/// <summary>
/// timex 的 result（JSON schema：command, child_output, runs, warmup_runs, timings[], statistics, resources, environment，以及可选 sampling）。
/// 人类轨与机器轨共用该数据模型（conventions §3.1：禁止两套逻辑）。
/// resources 为顶层可空聚合（CPU 取各轮平均、峰值类取各轮最大；未开 --resources 或平台不支持采集时为 null）。
/// environment 为环境快照（JSON 轨恒定输出；由 Cli 层采集注入，Core 不读环境）。
/// sampling 仅自动采样时非 null；序列化时省略 null，避免未开启的成功 JSON 多出一个键。
/// </summary>
internal sealed record TimexResult(
    string Command, int Runs, int WarmupRuns,
    IReadOnlyList<RunTiming> Timings, TimingStatistics Statistics,
    ResourceSnapshot? Resources = null,
    EnvironmentDto? Environment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SamplingSummary? Sampling = null,
    string ChildOutput = "inherit")
{
    /// <summary>
    /// 人类轨报告：单轮时为紧凑三行（命令 / 耗时 / 退出码），多轮时为逐轮表格 + 统计摘要。
    /// 颜色仅用于段标题与非 0 退出码的强调，无色时信息不丢失（conventions §3.3）。
    /// 环境段仅在 -v 及以上（showEnvironment）时追加，默认人类轨不显示。
    /// </summary>
    internal string ToHumanBlock(bool color, bool resourcesRequested = false, bool showEnvironment = false, bool excludeFailures = false)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("Command:", color)} {Command}\n");
        if (excludeFailures)
        {
            sb.Append($"测量 {Runs} 轮，参与统计 {Statistics.Count} 轮，非 0 退出 {Statistics.NonzeroRuns} 轮。\n");
            if (Statistics.Count == 0) sb.Append("没有可统计的成功轮次。\n");
        }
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
        }
        else
        {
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
            // p95/p99 在样本不足 20 时为 null（百分位统计意义不足），人类轨直接跳过该行，不留空行
            foreach ((string Name, double? Value, string? Unit) row in new (string, double?, string?)[]
            {
                ("min", Statistics.MinMs, "ms"),
                ("max", Statistics.MaxMs, "ms"),
                ("avg", Statistics.AvgMs, "ms"),
                ("median", Statistics.MedianMs, "ms"),
                ("stddev", Statistics.StddevMs, "ms"),
                ("p95", Statistics.P95Ms, "ms"),
                ("p99", Statistics.P99Ms, "ms"),
                ("total", Statistics.Count > 0 ? Statistics.TotalMs : null, "ms"),
                ("nonzero", Statistics.NonzeroRuns > 0 ? Statistics.NonzeroRuns : null, "runs"),
            })
            {
                if (row.Value is null) continue;
                string unit = row.Unit ?? "ms";
                string rendered = unit == "ms" ? FormatMs(row.Value.Value) : row.Value.Value.ToString("0");
                sb.Append($"  {row.Name.PadRight(8)}{rendered.PadLeft(width)} {unit}\n");
            }
        }
        AppendSampling(sb, color);
        AppendResources(sb, color, resourcesRequested);
        if (showEnvironment && Environment is not null)
        {
            AppendEnvironment(sb, color);
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// 自动采样段：目标、实际累计、是否达标、停止原因。与 <see cref="Sampling"/> 同源；未开启时不输出。
    /// 毫秒展示保留一位小数，与人类轨其他耗时列一致。
    /// </summary>
    private void AppendSampling(StringBuilder sb, bool color)
    {
        if (Sampling is null)
        {
            return;
        }

        SamplingSummary sampling = Sampling;
        int width = Math.Max(FormatMs(sampling.MinTimeMs).Length, FormatMs(sampling.ElapsedMs).Length);
        sb.Append($"\n{Label("Sampling:", color)}\n");
        sb.Append($"  {"target".PadRight(8)}{FormatMs(sampling.MinTimeMs).PadLeft(width)} ms\n");
        sb.Append($"  {"elapsed".PadRight(8)}{FormatMs(sampling.ElapsedMs).PadLeft(width)} ms\n");
        sb.Append($"  {"met".PadRight(8)}{(sampling.TargetMet ? "yes" : "no")}\n");
        sb.Append($"  {"stop".PadRight(8)}{sampling.StopReason}\n");
    }

    /// <summary>
    /// 资源段（仅 --resources 开启时追加）：采集成功则按平台列出字段集——
    /// Windows 为峰值内存（MiB）+ CPU user/sys/total（ms）四行；Linux/macOS 为 max rss（MiB）+ CPU 三行
    /// + 缺页/上下文切换四行（整数计数）；两者均以 1 位小数呈现时间与内存。已请求但平台不支持时追加一行说明，
    /// 支持平台上采集失败（降级为 null）则静默——与 Windows 既有行为一致，不因采集异常污染结果轨。
    /// </summary>
    private void AppendResources(StringBuilder sb, bool color, bool resourcesRequested)
    {
        if (!resourcesRequested)
        {
            return;
        }
        if (Resources is null)
        {
            if (!ResourceSnapshot.PlatformSupported)
            {
                sb.Append($"\n{Label("Resources:", color)} 当前平台不支持资源采集\n");
            }
            return;
        }
        sb.Append($"\n{Label("Resources:", color)}\n");
        ResourceSnapshot r = Resources;
        if (r.IsUnix)
        {
            if (r.MaxRssBytes is long rss)
            {
                sb.Append($"  {"max rss".PadRight(12)}{FormatMib(rss)} MiB\n");
            }
            sb.Append($"  {"cpu user".PadRight(12)}{r.UserCpuMs:F1} ms\n");
            sb.Append($"  {"cpu sys".PadRight(12)}{r.PrivilegedCpuMs:F1} ms\n");
            sb.Append($"  {"cpu total".PadRight(12)}{r.TotalCpuMs:F1} ms\n");
            sb.Append($"  {"minflt".PadRight(12)}{r.MinorPageFaults ?? 0}\n");
            sb.Append($"  {"majflt".PadRight(12)}{r.MajorPageFaults ?? 0}\n");
            sb.Append($"  {"nvcsw".PadRight(12)}{r.VoluntaryContextSwitches ?? 0}\n");
            sb.Append($"  {"nivcsw".PadRight(12)}{r.InvoluntaryContextSwitches ?? 0}\n");
            return;
        }
        // Windows 路径（v0.2 起逐字节不变）
        sb.Append($"  {"peak mem".PadRight(12)}{FormatMib(r.PeakWorkingSetBytes)} MiB\n");
        sb.Append($"  {"cpu user".PadRight(12)}{r.UserCpuMs:F1} ms\n");
        sb.Append($"  {"cpu sys".PadRight(12)}{r.PrivilegedCpuMs:F1} ms\n");
        sb.Append($"  {"cpu total".PadRight(12)}{r.TotalCpuMs:F1} ms\n");
    }

    /// <summary>环境段（仅 -v 及以上时追加）：os/arch/cpus/memory/cwd，供复现性参考。</summary>
    private void AppendEnvironment(StringBuilder sb, bool color)
    {
        sb.Append($"\n{Label("Environment:", color)}\n");
        sb.Append($"  {"os".PadRight(12)}{Environment!.OsName} ({Environment.OsArch})\n");
        sb.Append($"  {"cpus".PadRight(12)}{Environment.ProcessorCount}\n");
        sb.Append($"  {"memory".PadRight(12)}{FormatMib(Environment.TotalMemoryBytes)} MiB\n");
        sb.Append($"  {"cwd".PadRight(12)}{Environment.Cwd}\n");
    }

    /// <summary>-q 形态：只输出平均耗时的毫秒数（便于 <c>$(timex -q -- cmd)</c> 直接参与计算）。</summary>
    internal string ToQuietLine() => Statistics.AvgMs is double avg ? FormatMs(avg) : "N/A";

    /// <summary>耗时统一保留一位小数（毫秒），人类轨各列以此对齐。</summary>
    private static string FormatMs(double milliseconds) => $"{milliseconds:F1}";

    /// <summary>字节数转 MiB，保留一位小数（人类轨资源段用）。</summary>
    private static string FormatMib(long bytes) => $"{bytes / (1024.0 * 1024.0):F1}";

    /// <summary>非 0 退出码以红色强调（无色时仍为数字本身）。</summary>
    private static string ExitCodeText(int exitCode, bool color)
        => color && exitCode != 0 ? $"\e[31m{exitCode}\e[0m" : exitCode.ToString();

    /// <summary>段标题/字段名：启用颜色时以 ANSI 青色呈现（自实现转义，不引第三方库）。</summary>
    private static string Label(string text, bool color) => color ? $"\e[36m{text}\e[0m" : text;
}
