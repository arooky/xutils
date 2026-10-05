using System.Globalization;

namespace Runx;

/// <summary>
/// 时长解析（纯函数，零 I/O）：支持 <c>500ms</c>、<c>5s</c>、<c>1.5s</c>、<c>1m</c>、<c>1m30s</c> 等
/// “数值 + 单位”组合形态，单位 ∈ ms|s|m，多段相加。
/// 非法形态一律抛 <see cref="RunxException.InvalidDuration"/>（退出码 3）。
/// 单段或累计后不是有限值、或超出 <see cref="TimeSpan"/> 可表示范围，同样按非法时长拒绝。
/// 正时长规则不变：<c>0s</c> / <c>0ms</c> 与负值仍非法。
/// </summary>
internal static class DurationParser
{
    /// <summary>
    /// 解析时长字符串。允许前后空白与多段拼接（如 <c>1m30s</c>）；
    /// 缺单位（<c>5</c>）、未知单位（<c>5x</c>）、缺数值（<c>ms</c>）、非正值（<c>0s</c>）均视为非法。
    /// 超出 <see cref="TimeSpan"/> 的有限值亦非法。
    /// </summary>
    internal static TimeSpan Parse(string input)
    {
        ReadOnlySpan<char> span = (input ?? "").AsSpan().Trim();
        if (span.IsEmpty)
        {
            throw RunxException.InvalidDuration(input ?? "");
        }

        double milliseconds = 0;
        int i = 0;
        while (i < span.Length)
        {
            int numberStart = i;
            while (i < span.Length && (char.IsAsciiDigit(span[i]) || span[i] == '.'))
            {
                i++;
            }
            if (i == numberStart
                || !double.TryParse(span[numberStart..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                throw RunxException.InvalidDuration(input!);
            }

            int unitStart = i;
            while (i < span.Length && char.IsAsciiLetter(span[i]))
            {
                i++;
            }
            double segmentMs = span[unitStart..i] switch
            {
                "ms" => value,
                "s" => value * 1000,
                "m" => value * 60_000,
                _ => throw RunxException.InvalidDuration(input!),
            };
            // 单段换算成非有限值（超过 double 范围）不是合法超时。
            if (!double.IsFinite(segmentMs))
            {
                throw RunxException.InvalidDuration(input!);
            }

            milliseconds += segmentMs;
            // 多段各自可表示，相加后溢出 double 同样非法。
            if (!double.IsFinite(milliseconds))
            {
                throw RunxException.InvalidDuration(input!);
            }
        }

        // 正时长：0 与负值仍拒绝；非有限值在上面已拒绝，这里再守一次。
        if (!double.IsFinite(milliseconds) || milliseconds <= 0)
        {
            throw RunxException.InvalidDuration(input!);
        }

        try
        {
            return TimeSpan.FromMilliseconds(milliseconds);
        }
        catch (OverflowException)
        {
            // 有限但超出 TimeSpan 可表示范围。只接这一处，不在入口做 catch-all。
            throw RunxException.InvalidDuration(input!);
        }
    }
}
