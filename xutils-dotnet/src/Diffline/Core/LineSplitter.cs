using System.Text;

namespace Diffline;

/// <summary>
/// 按换行切分行（设计文档 §2.2）。纯函数，零 I/O。
/// 空输入为 0 行；末尾换行不额外产生空行。
/// </summary>
internal static class LineSplitter
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>切分一份字符序列。识别 LF / CRLF / 单独 CR；行内容不含换行符。</summary>
    internal static string[] Split(ReadOnlySpan<char> text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = new List<string>();
        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\n' or '\r')
            {
                lines.Add(text[start..i].ToString());
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                i++;
                start = i;
                continue;
            }

            i++;
        }

        if (start < text.Length)
        {
            lines.Add(text[start..].ToString());
        }

        return [.. lines];
    }

    /// <summary>
    /// 去掉每行首尾 Unicode 空白（设计文档 §2.2.1）。不折叠行内空白。纯函数，零 I/O。
    /// </summary>
    internal static string[] TrimEnds(IReadOnlyList<string> lines)
    {
        var trimmed = new string[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            trimmed[i] = lines[i].Trim();
        }

        return trimmed;
    }

    /// <summary>剥离 UTF-8 BOM 后严格解码。非法 UTF-8 抛 <see cref="DifflineException"/>。</summary>
    internal static string DecodeUtf8(ReadOnlySpan<byte> utf8, string source)
    {
        ReadOnlySpan<byte> payload = StripBom(utf8);
        try
        {
            return Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            throw DifflineException.InvalidEncoding(source);
        }
    }

    internal static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            return utf8[3..];
        }

        return utf8;
    }
}
