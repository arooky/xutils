using System.Globalization;

namespace Timex;

/// <summary>
/// 时长解析（纯函数，零 I/O）：支持 <c>500ms</c>、<c>5s</c>、<c>1.5s</c>、<c>1m</c>、<c>1m30s</c> 等
/// “数值 + 单位”组合形态，单位 ∈ ms|s|m，多段相加。
/// 非法形态一律抛 <see cref="TimexException.InvalidDuration"/>（退出码 3）。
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
            milliseconds += span[unitStart..i] switch
            {
                "ms" => value,
                "s" => value * 1000,
                "m" => value * 60_000,
                _ => throw TimexException.InvalidDuration(input!),
            };
        }

        // 语法合法但时长为 0（如 0s）对超时无意义，按非法输入拒绝
        if (milliseconds <= 0)
        {
            throw TimexException.InvalidDuration(input!);
        }
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
