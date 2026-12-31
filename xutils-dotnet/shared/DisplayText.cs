using System.Globalization;
using System.Text;

namespace XUtils.Cli;

/// <summary>供人类可读字段使用。应先转义输入，再添加程序自己的颜色与布局。</summary>
internal static class DisplayText
{
    // Unicode Bidi_Control 覆盖方向标记、嵌入、覆盖、隔离及其结束符。
    internal static bool NeedsEscape(char value) => value == '\\' || char.IsControl(value)
        || value is '\u061c' or '\u200e' or '\u200f' or '\u2028' or '\u2029'
            or (>= '\u202a' and <= '\u202e') or (>= '\u2066' and <= '\u2069');

    internal static string Escape(string value) => EscapeCore(value, quoted: false);

    /// <summary>仅补齐已加引号的 JSON 字面量中仍为原字符的控制码，不重复转义反斜杠。</summary>
    internal static string EscapeJsonControls(string quoted) => EscapeCore(quoted, quoted: true);

    private static string EscapeCore(string value, bool quoted)
    {
        StringBuilder? output = null;
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!NeedsEscape(c) || (quoted && c == '\\')) continue;

            output ??= new StringBuilder(value.Length);
            output.Append(value, start, i - start);
            start = i + 1;
            if (quoted)
            {
                output.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                continue;
            }

            output.Append(c switch
            {
                '\\' => @"\\",
                '\n' => @"\n",
                '\r' => @"\r",
                '\t' => @"\t",
                <= '\u00ff' => @"\x" + ((int)c).ToString("x2", CultureInfo.InvariantCulture),
                _ => @"\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
            });
        }
        return output is null ? value : output.Append(value, start, value.Length - start).ToString();
    }
}
