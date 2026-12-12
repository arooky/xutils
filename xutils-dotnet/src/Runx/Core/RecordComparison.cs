using System.Text;

namespace Runx;

internal static class RecordComparison
{
    private const int Window = 65536;

    internal static Comparison Compare(string before, string after, bool textDiff)
        => RunRecordStore.WithCaptures(before, strict: true, (_, left, leftOut, leftErr) =>
            RunRecordStore.WithCaptures(after, strict: true, (_, right, rightOut, rightErr) =>
                new Comparison(left.Command != right.Command, !left.Argv.SequenceEqual(right.Argv, StringComparer.Ordinal),
                    Outcome.From(left), Outcome.From(right),
                    right.DurationMs - left.DurationMs is double delta ? Math.Round(delta, 3) : null,
                    CompareStream(leftOut, rightOut, textDiff), CompareStream(leftErr, rightErr, textDiff))));

    internal static StreamDifference CompareStream(Stream left, Stream right, bool textDiff)
    {
        long before = left.Length, after = right.Length;
        byte[] a = new byte[Window], b = new byte[Window];
        int na = (int)Math.Min(Window, before), nb = (int)Math.Min(Window, after);
        left.ReadExactly(a, 0, na);
        right.ReadExactly(b, 0, nb);
        bool changed = before != after || !a.AsSpan(0, na).SequenceEqual(b.AsSpan(0, nb));
        TextDifference? summary = textDiff
            ? Summarize(a.AsSpan(0, na), b.AsSpan(0, nb), before > na, after > nb) : null;

        // 两个长度相同的长流继续逐块比较，摘要窗口不决定原字节是否相同。
        for (long remaining = before - na; !changed && remaining > 0; remaining -= Window)
        {
            int n = (int)Math.Min(Window, remaining);
            left.ReadExactly(a, 0, n);
            right.ReadExactly(b, 0, n);
            changed = !a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n));
        }
        return new(before, after, changed, summary);
    }

    private static TextDifference Summarize(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, bool aCut, bool bCut)
    {
        bool cut = aCut || bCut;
        if (!IsText(a, aCut) || !IsText(b, bCut)) return new("binary", null, cut);
        int common = a.CommonPrefixLength(b);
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
