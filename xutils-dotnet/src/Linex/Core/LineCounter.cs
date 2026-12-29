using System.Buffers;
using System.Text;

namespace Linex;

/// <summary>单份文本的行统计。四桶始终按同一次切分累计。</summary>
internal readonly record struct LineStats(
    int Lines,
    int Empty,
    int Nonempty,
    int Longest,
    int Bucket0To40 = 0,
    int Bucket41To80 = 0,
    int Bucket81To120 = 0,
    int Bucket121Plus = 0,
    int? LongestLine = null);

/// <summary>量度只在显式要求时计算。</summary>
internal readonly record struct Utf8Count(LineStats Stats, TextMetrics? Metrics);

/// <summary>一份文本一个计数器。只保留跨块状态和确实需要输出的命中，不保留行正文。</summary>
internal ref struct LineCounter(string source, int? longerThan, bool textMetrics)
{
    private int lines, empty, longest, length;
    private int? longestLine;
    private int b040, b4180, b81120, b121;
    private long bytes, scalars, words;
    private bool hasText, inWord, afterCr, invalid;
    private List<LongLineHit>? pendingHits;

    /// <summary>
    /// 返回末尾仍需后续字节的长度（0 到 3），由调用方原样接入下一块。
    /// 首个非法序列只标记失败，让读取方继续判断 I/O 错误和目录二进制前缀。
    /// </summary>
    internal int AppendUtf8(ReadOnlySpan<byte> data)
    {
        if (invalid) return 0;
        while (!data.IsEmpty)
        {
            var status = Rune.DecodeFromUtf8(data, out Rune rune, out int used);
            if (status == OperationStatus.NeedMoreData) return data.Length;
            if (status != OperationStatus.Done)
            {
                invalid = true;
                return 0;
            }

            // 只剥离开头的一个 BOM。原始字节数含 BOM，标量数不含它。
            if (bytes != 0 || rune.Value != 0xFEFF) Append(rune);
            bytes = checked(bytes + used);
            data = data[used..];
        }
        return 0;
    }

    private void Append(Rune rune)
    {
        bool whitespace = Rune.IsWhiteSpace(rune);
        if (textMetrics)
        {
            scalars++;
            if (!whitespace && !inWord) words++;
            inWord = !whitespace;
        }

        // CR 立即结行，下一块开头的 LF 仅计入量度。
        bool pairedLf = afterCr && rune.Value == '\n';
        afterCr = rune.Value == '\r';
        if (pairedLf) return;
        if (afterCr || rune.Value == '\n')
        {
            EndLine();
            return;
        }
        if (length == int.MaxValue) throw LinexException.CountOverflow();
        length++;
        hasText |= !whitespace;
    }

    private void EndLine()
    {
        if (lines == int.MaxValue) throw LinexException.CountOverflow();
        lines++;
        if (!hasText) empty++;
        // 第一行即使长度为零也有位置。相同长度保留较早的行。
        if (longestLine is null || length > longest)
        {
            longest = length;
            longestLine = lines;
        }
        if (length <= 40) b040++;
        else if (length <= 80) b4180++;
        else if (length <= 120) b81120++;
        else b121++;

        if (longerThan is int limit && length > limit)
            (pendingHits ??= []).Add(new LongLineHit(source, lines, length));
        length = 0;
        hasText = false;
    }

    /// <summary>读取成功后才提交此文件的命中，截断或非法文本不能污染别的文件。</summary>
    internal Utf8Count Finish(int remaining, List<LongLineHit>? hits)
    {
        if (invalid || remaining != 0) throw LinexException.InvalidEncoding(source);
        if (length != 0) EndLine();
        if (pendingHits is not null) hits?.AddRange(pendingHits);
        var stats = new LineStats(lines, empty, lines - empty, longest, b040, b4180, b81120, b121, longestLine);
        return new Utf8Count(stats, textMetrics ? new TextMetrics(bytes, scalars, words) : null);
    }

    /// <summary>已解码文本不再剥离 BOM。</summary>
    internal static LineStats Count(ReadOnlySpan<char> text, string path = "-", int? longerThan = null,
        List<LongLineHit>? hits = null)
    {
        var counter = new LineCounter(path, longerThan, false);
        foreach (Rune rune in text.EnumerateRunes()) counter.Append(rune);
        return counter.Finish(0, hits).Stats;
    }

    internal static LineStats CountUtf8(ReadOnlySpan<byte> utf8, string source, int? longerThan = null,
        List<LongLineHit>? hits = null)
        => CountUtf8(utf8, source, longerThan, hits, textMetrics: false).Stats;

    internal static Utf8Count CountUtf8(ReadOnlySpan<byte> utf8, string source, int? longerThan,
        List<LongLineHit>? hits, bool textMetrics)
    {
        var counter = new LineCounter(source, longerThan, textMetrics);
        return counter.Finish(counter.AppendUtf8(utf8), hits);
    }

    /// <summary>前 8 KiB 是否含 NUL（目录展开时视为二进制）。</summary>
    internal static bool HasNulPrefix(ReadOnlySpan<byte> bytes, int prefixLength = 8192)
        => bytes[..Math.Min(bytes.Length, prefixLength)].Contains((byte)0);
}
