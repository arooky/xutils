using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Runx;

internal static class RecordComparison
{
    private const int Window = 65536;

    internal static Comparison Result(RunReport left, RunReport right, StreamDifference stdout,
        StreamDifference stderr, ComparisonInputs? reports)
        => new(left.Command != right.Command, !left.Argv.SequenceEqual(right.Argv, StringComparer.Ordinal),
            Outcome.From(left), Outcome.From(right),
            right.DurationMs - left.DurationMs is double delta ? Math.Round(delta, 3) : null, stdout, stderr)
        {
            Context = ContextDifference.Between(left.Context, right.Context),
            Diagnostics = reports?.Summarize(left, right),
        };

    internal static StreamDifference CompareStream(Stream left, Stream right, bool textDiff,
        string? expectedLeft = null, string? expectedRight = null, bool byteDiff = false)
    {
        using var a = new Capture(left, expectedLeft);
        using var b = new Capture(right, expectedRight);
        var difference = Scan(a, b, textDiff, byteDiff);
        a.Verify();
        b.Verify();
        return difference;
    }

    // 首差和文本窗口可先确定。只有两侧都校验通过，调用者才能使用这些结果。
    internal static StreamDifference Scan(Capture left, Capture right, bool textDiff, bool byteDiff)
    {
        bool distinct = left.Digest is not null && right.Digest is not null && left.Digest != right.Digest;
        long before = left.Length, after = right.Length;
        bool knownDifferent = before != after || distinct;
        if (!byteDiff && !textDiff && distinct) return new(before, after, true, null);

        long shared = Math.Min(before, after);
        bool bytesOnly = byteDiff && !textDiff;
        var a = left.ReadBlock(bytesOnly ? shared : before);
        var b = right.ReadBlock(bytesOnly ? shared : after);
        int common = a.CommonPrefixLength(b);
        TextDifference? summary = textDiff
            ? Summarize(a, b, common, before > a.Length, after > b.Length) : null;
        if (!byteDiff && knownDifferent) return new(before, after, true, summary);

        long matched = common;
        while (matched < shared && common == Window)
        {
            common = left.ReadBlock(shared - matched).CommonPrefixLength(right.ReadBlock(shared - matched));
            matched += common;
        }
        bool changed = matched != before || matched != after;
        if (distinct && !changed) throw RunxException.InvalidRecord("捕获内容在比较期间发生变化");
        return new(before, after, changed, summary, byteDiff ? new ByteDifference(changed ? matched : null) : null);
    }

    internal sealed class Capture(Stream stream, string? digest) : IDisposable
    {
        internal long Length { get; } = stream.Length;
        internal string? Digest { get; } = digest;
        private readonly IncrementalHash? _hash = digest is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private byte[]? _buffer;
        private long _read;

        internal ReadOnlySpan<byte> ReadBlock(long remaining)
        {
            int count = (int)Math.Min(Window, remaining);
            if (count == 0) return [];
            _buffer ??= ArrayPool<byte>.Shared.Rent((int)Math.Min(Window, Length));
            Span<byte> block = _buffer.AsSpan(0, count);
            stream.ReadExactly(block);
            _hash?.AppendData(block);
            _read += count;
            return block;
        }

        internal void Verify()
        {
            if (_hash is null) return;
            // 首差可能出现在第一块，摘要仍须覆盖尾部及较长侧的全部额外内容。
            while (_read < Length) ReadBlock(Length - _read);
            if (Convert.ToHexStringLower(_hash.GetHashAndReset()) != Digest)
                throw RunxException.InvalidRecord("捕获文件内容与记录不符");
        }

        public void Dispose()
        {
            _hash?.Dispose();
            if (_buffer is not null) ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
        }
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
