using System.Text;

namespace Runx;

internal static class RecordComparison
{
    private const int Window = 65536;

    internal static Comparison Compare(string before, string after, bool textDiff, bool byteDiff, ComparisonInputs? reports = null)
        => RunRecordStore.WithCaptures(before, strict: true, (_, left, leftOut, leftErr) =>
            RunRecordStore.WithCaptures(after, strict: true, (_, right, rightOut, rightErr) =>
                new Comparison(left.Command != right.Command, !left.Argv.SequenceEqual(right.Argv, StringComparer.Ordinal),
                    Outcome.From(left), Outcome.From(right),
                    right.DurationMs - left.DurationMs is double delta ? Math.Round(delta, 3) : null,
                    CompareStream(leftOut, rightOut, textDiff, left.Digests?.Stdout, right.Digests?.Stdout, byteDiff),
                    CompareStream(leftErr, rightErr, textDiff, left.Digests?.Stderr, right.Digests?.Stderr, byteDiff))
                {
                    Context = ContextDifference.Between(left.Context, right.Context),
                    Diagnostics = reports?.Summarize(left, right),
                }));

    internal static StreamDifference CompareStream(Stream left, Stream right, bool textDiff,
        string? verifiedLeft = null, string? verifiedRight = null, bool byteDiff = false)
    {
        long before = left.Length, after = right.Length;
        // 走到这里两侧已完整校验。不同摘要足以证明字节不同，相同摘要仍逐字节确认。
        bool distinct = verifiedLeft is not null && verifiedRight is not null && verifiedLeft != verifiedRight;
        bool knownDifferent = before != after || distinct;
        if (!byteDiff && !textDiff && distinct) return new(before, after, true, null);

        // 单独定位字节可只读重叠区。文本诊断和原有比较沿用两侧各自的首块。
        long shared = Math.Min(before, after);
        bool bytesOnly = byteDiff && !textDiff;
        int na = (int)Math.Min(Window, bytesOnly ? shared : before);
        int nb = (int)Math.Min(Window, bytesOnly ? shared : after);
        byte[] a = new byte[na], b = new byte[nb];
        left.ReadExactly(a);
        right.ReadExactly(b);
        int common = a.AsSpan().CommonPrefixLength(b);
        TextDifference? summary = textDiff
            ? Summarize(a, b, common, before > na, after > nb) : null;
        if (!byteDiff && knownDifferent) return new(before, after, true, summary);

        // 匹配到较短流的末尾时，首差就是短流长度。只累计实际匹配的字节数。
        long matched = common;
        while (matched < shared && common == Window)
        {
            int n = (int)Math.Min(Window, shared - matched);
            left.ReadExactly(a.AsSpan(0, n));
            right.ReadExactly(b.AsSpan(0, n));
            common = a.AsSpan(0, n).CommonPrefixLength(b.AsSpan(0, n));
            matched += common;
        }
        bool changed = matched != before || matched != after;
        if (distinct && !changed) throw RunxException.InvalidRecord("捕获内容在比较期间发生变化");
        return new(before, after, changed, summary, byteDiff ? new ByteDifference(changed ? matched : null) : null);
    }

    private static TextDifference Summarize(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int common, bool aCut, bool bCut)
    {
        bool cut = aCut || bCut;
        if (!IsText(a, aCut) || !IsText(b, bCut)) return new("binary", null, cut);
        if (common == a.Length && common == b.Length)
            return new(cut ? "prefix_equal" : "equal", null, cut);
        return new("different", a[..common].Count((byte)'\n') + 1, cut);
    }

    private static bool IsText(ReadOnlySpan<byte> bytes, bool truncated)
    {
        if (bytes.Contains((byte)0)) return false;
        try
        {
            var decoder = new UTF8Encoding(false, true).GetDecoder();
            decoder.GetCharCount(bytes, flush: !truncated);
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }
}
