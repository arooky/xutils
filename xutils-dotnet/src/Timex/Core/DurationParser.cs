using System.Globalization;

namespace Timex;

/// <summary>
/// 时长解析（纯函数，零 I/O）：支持 <c>500ms</c>、<c>5s</c>、<c>1.5s</c>、<c>1m</c>、<c>1m30s</c> 等
/// “数值 + 单位”组合形态，单位 ∈ ms|s|m，多段相加。
/// 非法形态一律抛 <see cref="TimexException.InvalidDuration"/>（退出码 3）。
/// 单段或累计后不是有限值、或超出 <see cref="TimeSpan"/> 可表示范围，同样按非法时长拒绝。
/// 超时必须大于 0：<c>0s</c> / <c>0ms</c> 仍非法。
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
            throw TimexException.InvalidDuration(input ?? "");
        }

        double milliseconds = 0;
        int i = 0;
        while (i < span.Length)
        {
            // 数值段：十进制数字与小数点（符号不接受，负时长无意义）
            int numberStart = i;
            while (i < span.Length && (char.IsAsciiDigit(span[i]) || span[i] == '.'))
            {
                i++;
            }
            if (i == numberStart
                || !double.TryParse(span[numberStart..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                throw TimexException.InvalidDuration(input!);
            }

            // 单位段：紧随其后的字母序列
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
                _ => throw TimexException.InvalidDuration(input!),
            };
            // 单段换算成非有限值（超过 double 范围）不是合法超时。
            if (!double.IsFinite(segmentMs))
            {
                throw TimexException.InvalidDuration(input!);
            }

            milliseconds += segmentMs;
            // 多段各自可表示，相加后溢出 double 同样非法。
            if (!double.IsFinite(milliseconds))
            {
                throw TimexException.InvalidDuration(input!);
            }
        }

        // 语法合法但时长为 0（如 0s）对超时无意义，按非法输入拒绝。
        if (milliseconds <= 0 || !double.IsFinite(milliseconds))
        {
            throw TimexException.InvalidDuration(input!);
        }

        try
        {
            return TimeSpan.FromMilliseconds(milliseconds);
        }
        catch (OverflowException)
        {
            // 有限但超出 TimeSpan 可表示范围。只接这一处，不在入口做 catch-all。
            throw TimexException.InvalidDuration(input!);
        }
    }
}
