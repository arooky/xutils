using System.Text;

namespace Runx;

/// <summary>
/// 一路捕获的有界尾段（设计文档 §4.2）。
/// <see cref="Text"/> 是机器轨字段；人类轨预览只转义这份文本，不再解码一次。
/// </summary>
internal sealed record TailSegment(string Base64, int Bytes, bool Truncated, string Text)
{
    /// <summary>
    /// 由末尾原字节构造尾段。<paramref name="totalBytes"/> 是该路捕获总长度，不是尾段长度。
    /// <c>truncated</c> 当且仅当总长度大于 N。空切片得到空 base64 / text，且不标记截断。
    /// </summary>
    internal static TailSegment From(ReadOnlySpan<byte> tail, long totalBytes, int limit)
    {
        string base64 = tail.Length == 0 ? "" : Convert.ToBase64String(tail);
        string text = Encoding.UTF8.GetString(tail);
        return new TailSegment(base64, tail.Length, totalBytes > limit, text);
    }

    /// <summary>
    /// 人类轨预览：转义反斜杠与控制字符，避免终端执行捕获里的控制序列。
    /// 可以含在字符中间截断后的 U+FFFD，不表示字符完整。截断时追加标记。
    /// </summary>
    internal string ToPreview()
    {
        return Escape(Text) + (Truncated ? " [truncated]" : "");
    }

    internal static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            AppendEscaped(sb, rune);
        }

        return sb.ToString();
    }

    private static void AppendEscaped(StringBuilder sb, Rune rune)
    {
        switch (rune.Value)
        {
            case '\\':
                sb.Append("\\\\");
                break;
            case '\n':
                sb.Append("\\n");
                break;
            case '\r':
                sb.Append("\\r");
                break;
            case '\t':
                sb.Append("\\t");
                break;
            default:
                if (rune.Value < 0x20 || rune.Value == 0x7F || (rune.Value >= 0x80 && rune.Value <= 0x9F))
                {
                    sb.Append("\\u");
                    sb.Append(rune.Value.ToString("x4"));
                }
                else
                {
                    sb.Append(rune.ToString());
                }

                break;
        }
    }
}
