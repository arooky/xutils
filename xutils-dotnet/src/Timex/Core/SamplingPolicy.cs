using System.Globalization;

namespace Timex;

/// <summary>自动采样预算：目标为未舍入累计毫秒，上限为测量轮数。</summary>
internal sealed record SamplingBudget(double MinTimeMs, int MaxRuns);

/// <summary>
/// 一轮结束后的停止判定（纯函数，零 I/O）。
/// 比较使用未舍入累计；同一轮同时达到目标和轮次上限时原因为 <see cref="SamplingPolicy.StopMinTime"/>。
/// </summary>
internal readonly record struct SamplingDecision(bool Stop, string? Reason);

/// <summary>自动采样的停止策略与 <c>--max-runs</c> 取值解析。</summary>
internal static class SamplingPolicy
{
    internal const int MinRuns = 1;
    internal const int MaxRunsLimit = 100_000;
    internal const string StopMinTime = "min_time";
    internal const string StopMaxRuns = "max_runs";

    /// <summary>
    /// 测量轮结束后是否停止。<paramref name="elapsedUnroundedMs"/> 含本轮未舍入耗时，
    /// <paramref name="completedRuns"/> 为已完成的测量轮数（不含预热）。
    /// </summary>
    internal static SamplingDecision Decide(
        double elapsedUnroundedMs, int completedRuns, double minTimeMs, int maxRuns)
    {
        if (elapsedUnroundedMs >= minTimeMs)
        {
            return new SamplingDecision(true, StopMinTime);
        }

        if (completedRuns >= maxRuns)
        {
            return new SamplingDecision(true, StopMaxRuns);
        }

        return new SamplingDecision(false, null);
    }

    /// <summary>
    /// 把未舍入累计收成输出模型。达标与否仍按未舍入比较，不按已保留三位小数的展示值。
    /// </summary>
    internal static SamplingSummary Summarize(SamplingBudget budget, double elapsedUnroundedMs, string stopReason)
        => new(
            Math.Round(budget.MinTimeMs, 3),
            budget.MaxRuns,
            Math.Round(elapsedUnroundedMs, 3),
            elapsedUnroundedMs >= budget.MinTimeMs,
            stopReason);

    /// <summary>
    /// 解析 <c>--max-runs</c>。只接受十进制整数（可有空白与前导零），数值必须落在 1..100000。
    /// 非法值抛 <see cref="TimexException.InvalidMaxRuns"/>（退出码 3）。
    /// </summary>
    internal static int ParseMaxRuns(string? input)
    {
        string token = (input ?? "").Trim();
        if (token.Length == 0 || !IsAsciiDigits(token)
            || !long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            || value < MinRuns || value > MaxRunsLimit)
        {
            throw TimexException.InvalidMaxRuns(input ?? "");
        }

        return (int)value;
    }

    private static bool IsAsciiDigits(string token)
    {
        foreach (char ch in token)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }
}
