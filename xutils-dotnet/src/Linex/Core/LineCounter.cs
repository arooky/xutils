using System.Text;

namespace Linex;

/// <summary>单份文本的行统计（设计文档 §2.2）。纯函数，零 I/O。四桶始终按同一次切分累计。</summary>
internal readonly record struct LineStats(
    int Lines,
    int Empty,
    int Nonempty,
    int Longest,
    int Bucket0To40 = 0,
    int Bucket41To80 = 0,
    int Bucket81To120 = 0,
    int Bucket121Plus = 0);

/// <summary>一次调用的行统计与可选文本量度。量度只在显式要求时计算。</summary>
internal readonly record struct Utf8Count(LineStats Stats, TextMetrics? Metrics);

/// <summary>
/// 按换行切分行并统计空行 / 非空 / 最长行。输入为已解码文本（BOM 已剥离）。
/// </summary>
internal static class LineCounter
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>统计一份字符序列。空输入为 0 行；末尾换行不额外产生空行。</summary>
    internal static LineStats Count(ReadOnlySpan<char> text)
        => Count(text, path: "-", longerThan: null, hits: null);

    /// <summary>
    /// 与 <see cref="Count(ReadOnlySpan{char})"/> 同一次切分；若 <paramref name="hits"/> 非空，
    /// 则收集 rune 数严格大于 <paramref name="longerThan"/> 的行。
    /// </summary>
    internal static LineStats Count(
        ReadOnlySpan<char> text,
        string path,
        int? longerThan,
        List<LongLineHit>? hits)
    {
        if (text.Length == 0)
        {
            return new LineStats(0, 0, 0, 0);
        }

        int lines = 0, empty = 0, nonempty = 0, longest = 0;
        int b040 = 0, b4180 = 0, b81120 = 0, b121 = 0;
        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\n' or '\r')
            {
                Accumulate(
                    text[start..i],
                    ref lines, ref empty, ref nonempty, ref longest,
                    ref b040, ref b4180, ref b81120, ref b121,
                    path, longerThan, hits);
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
            Accumulate(
                text[start..],
                ref lines, ref empty, ref nonempty, ref longest,
                ref b040, ref b4180, ref b81120, ref b121,
                path, longerThan, hits);
        }

        return new LineStats(lines, empty, nonempty, longest, b040, b4180, b81120, b121);
    }

    /// <summary>剥离 UTF-8 BOM 后严格解码并统计。非法 UTF-8 抛 <see cref="LinexException"/>。</summary>
    internal static LineStats CountUtf8(ReadOnlySpan<byte> utf8, string source)
        => CountUtf8(utf8, source, longerThan: null, hits: null);

    /// <summary>同 <see cref="CountUtf8(ReadOnlySpan{byte}, string)"/>，可选收集超长行。</summary>
    internal static LineStats CountUtf8(
        ReadOnlySpan<byte> utf8,
        string source,
        int? longerThan,
        List<LongLineHit>? hits)
        => CountUtf8(utf8, source, longerThan, hits, textMetrics: false).Stats;

    /// <summary>
    /// 一次严格解码，同时走现有行统计。textMetrics 为真时，用同一份解码结果计算量度，不再读第二遍字节。
    /// </summary>
    internal static Utf8Count CountUtf8(
        ReadOnlySpan<byte> utf8,
        string source,
        int? longerThan,
        List<LongLineHit>? hits,
        bool textMetrics)
    {
        ReadOnlySpan<byte> payload = StripBom(utf8);
        string text;
        try
        {
            text = Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            throw LinexException.InvalidEncoding(source);
        }

        LineStats stats = Count(text, source, longerThan, hits);
        TextMetrics? metrics = textMetrics ? Measure(utf8, text) : null;
        return new Utf8Count(stats, metrics);
    }

    /// <summary>
    /// bytes 为成功解码前的原始 UTF-8 长度（含唯一前导 BOM 与换行）。
    /// scalars 为去掉该 BOM 后的全部 Unicode 标量，换行计入，CRLF 计两个。
    /// words 为 <see cref="Rune.IsWhiteSpace"/> 划分的最长非空白序列数。
    /// 组合字符与 ZWJ 不另起一词；这是空白分词，不是自然语言分词。
    /// </summary>
    internal static TextMetrics Measure(ReadOnlySpan<byte> rawUtf8, ReadOnlySpan<char> decodedWithoutLeadingBom)
    {
        long scalars = 0;
        long words = 0;
        bool inWord = false;
        foreach (Rune rune in decodedWithoutLeadingBom.EnumerateRunes())
        {
            scalars = checked(scalars + 1);
            if (Rune.IsWhiteSpace(rune))
            {
                inWord = false;
                continue;
            }

            if (!inWord)
            {
                words = checked(words + 1);
                inWord = true;
            }
        }

        long bytes = checked((long)rawUtf8.Length);
        return new TextMetrics(bytes, scalars, words);
    }

    /// <summary>前 8 KiB 是否含 NUL（目录展开时视为二进制）。</summary>
    internal static bool HasNulPrefix(ReadOnlySpan<byte> bytes, int prefixLength = 8192)
    {
        int n = Math.Min(bytes.Length, prefixLength);
        return bytes[..n].IndexOf((byte)0) >= 0;
    }

    internal static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            return utf8[3..];
        }

        return utf8;
    }

    private static void Accumulate(
        ReadOnlySpan<char> line,
        ref int lines,
        ref int empty,
        ref int nonempty,
        ref int longest,
        ref int b040,
        ref int b4180,
        ref int b81120,
        ref int b121,
        string path,
        int? longerThan,
        List<LongLineHit>? hits)
    {
        lines++;
        int runes = 0;
        bool isEmpty = true;
        foreach (Rune rune in line.EnumerateRunes())
        {
            runes++;
            if (!Rune.IsWhiteSpace(rune))
            {
                isEmpty = false;
            }
        }

        if (isEmpty)
        {
            empty++;
        }
        else
        {
            nonempty++;
        }

        if (runes > longest)
        {
            longest = runes;
        }

        if (runes <= 40)
        {
            b040++;
        }
        else if (runes <= 80)
        {
            b4180++;
        }
        else if (runes <= 120)
        {
            b81120++;
        }
        else
        {
            b121++;
        }

        if (hits is not null && longerThan is int n && runes > n)
        {
            hits.Add(new LongLineHit(path, lines, runes));
        }
    }
}
