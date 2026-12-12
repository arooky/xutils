using System.Text;

namespace Runx;

internal static class RecordComparison
{
    private const int Window = 65536;

    internal static Comparison Compare(string before, string after, bool textDiff, ComparisonInputs? reports = null)
        => RunRecordStore.WithCaptures(before, strict: true, (_, left, leftOut, leftErr) =>
            RunRecordStore.WithCaptures(after, strict: true, (_, right, rightOut, rightErr) =>
                new Comparison(left.Command != right.Command, !left.Argv.SequenceEqual(right.Argv, StringComparer.Ordinal),
                    Outcome.From(left), Outcome.From(right),
                    right.DurationMs - left.DurationMs is double delta ? Math.Round(delta, 3) : null,
                    CompareStream(leftOut, rightOut, textDiff, left.Digests?.Stdout, right.Digests?.Stdout),
                    CompareStream(leftErr, rightErr, textDiff, left.Digests?.Stderr, right.Digests?.Stderr))
                {
                    Context = ContextDifference.Between(left.Context, right.Context),
                    Diagnostics = reports?.Summarize(left, right),
                }));

    internal static StreamDifference CompareStream(Stream left, Stream right, bool textDiff,
        string? verifiedLeft = null, string? verifiedRight = null)
    {
        long before = left.Length, after = right.Length;
        // 走到这里两侧已完整校验。不同摘要足以证明字节不同，相同摘要仍逐字节确认。
        bool distinct = verifiedLeft is not null && verifiedRight is not null && verifiedLeft != verifiedRight;
        if (!textDiff && distinct) return new(before, after, true, null);
        bool changed = before != after || distinct;
        int na = (int)Math.Min(Window, before), nb = (int)Math.Min(Window, after);
        byte[] a = new byte[na], b = new byte[nb];
        left.ReadExactly(a, 0, na);
        right.ReadExactly(b, 0, nb);
        changed |= !a.AsSpan().SequenceEqual(b);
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
