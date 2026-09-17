using System.Globalization;

namespace Runx;

/// <summary>
/// 时长解析（纯函数，零 I/O）：支持 <c>500ms</c>、<c>5s</c>、<c>1.5s</c>、<c>1m</c>、<c>1m30s</c> 等
/// “数值 + 单位”组合形态，单位 ∈ ms|s|m，多段相加。
/// 非法形态一律抛 <see cref="RunxException.InvalidDuration"/>（退出码 3）。
/// </summary>
internal static class DurationParser
{
    /// <summary>
    /// 解析时长字符串。允许前后空白与多段拼接（如 <c>1m30s</c>）；
    /// 缺单位（<c>5</c>）、未知单位（<c>5x</c>）、缺数值（<c>ms</c>）、非正值（<c>0s</c>）均视为非法。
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
            milliseconds += span[unitStart..i] switch
            {
                "ms" => value,
                "s" => value * 1000,
                "m" => value * 60_000,
                _ => throw RunxException.InvalidDuration(input!),
            };
        }

        if (milliseconds <= 0)
        {
            throw RunxException.InvalidDuration(input!);
        }
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
