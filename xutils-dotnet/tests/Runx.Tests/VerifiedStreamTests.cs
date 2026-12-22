using Xunit.Abstractions;

namespace Runx.Tests;

public class VerifiedStreamTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0, 0, -1)]
    [InlineData(0, 4, -1)]
    [InlineData(10, 10, 0)]
    [InlineData(65536, 65536, 65535)]
    [InlineData(65537, 65537, 65536)]
    [InlineData(131075, 131075, 131074)]
    [InlineData(131075, 131075, -1)]
    [InlineData(65536, 131075, -1)]
    [InlineData(131075, 65537, -1)]
    [InlineData(200000, 199999, 65537)]
    public void ByteDiff_MatchesLinearScanWithShortReads(int n, int m, int change)
    {
        byte[] a = new byte[n], b = new byte[m];
        Array.Fill(a, (byte)'x');
        Array.Fill(b, (byte)'x');
        if (change >= 0) b[change] = 0xff;
        int i = 0;
        while (i < n && i < m && a[i] == b[i]) i++;
        long? expected = i == n && i == m ? null : i;
        using var left = new ShortReads(a, 37);
        using var right = new ShortReads(b, 103);
        string first = CaptureDigests.Compute(left), second = CaptureDigests.Compute(right);
        foreach (bool text in new[] { false, true })
        {
            left.Position = right.Position = 0;
            using var before = new RecordComparison.Capture(left, first);
            using var after = new RecordComparison.Capture(right, second);
            var diff = RecordComparison.Scan(before, after, text, byteDiff: true);
            Assert.Equal(expected, diff.ByteDiff!.FirstChangedOffset);
            Assert.Equal(expected.HasValue, diff.ContentChanged);
            Assert.Equal(text, diff.TextDiff != null);
            long bound = expected is long offset ? (offset / 65536 + 1) * 65536 : n;
            Assert.InRange(left.Position, 0, Math.Min(n, bound));
            Assert.InRange(right.Position, 0, Math.Min(m, bound));
            before.Verify();
            after.Verify();
            Assert.Equal(n, left.Position);
            Assert.Equal(m, right.Position);
            if (text && change >= 65536) Assert.Equal("prefix_equal", diff.TextDiff!.Status);
        }
    }

    private sealed class ShortReads(byte[] bytes, int limit) : MemoryStream(bytes)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, limit)]);
    }

    [Fact]
    public void ByteDiff_UsesLongOffsetsAndBoundedBuffers()
    {
        const long length = (long)int.MaxValue + 5;
        using var left = new ZeroStream(length);
        using var right = new ZeroStream(length + 1);
        var diff = RecordComparison.CompareStream(left, right, false, byteDiff: true);
        Assert.Equal(length, diff.ByteDiff!.FirstChangedOffset);
        Assert.Equal(65536, left.MaxRequest);
        Assert.Equal(65536, right.MaxRequest);
        Assert.Equal(length, left.Position);
        Assert.Equal(length, right.Position);
        output.WriteLine($"长前缀每侧复读 {length} 字节，单次请求至多 {left.MaxRequest} 字节");
    }

    private sealed class ZeroStream(long length) : MemoryStream
    {
        public override long Length => length;
        public override long Position { get; set; }
        internal int MaxRequest { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            MaxRequest = Math.Max(MaxRequest, buffer.Length);
            int count = (int)Math.Min(buffer.Length, length - Position);
            buffer[..count].Clear();
            Position += count;
            return count;
        }
    }

    [Fact]
    public void DigestDifference_SkipsOnlyRedundantReads()
    {
        const int length = 4 * 1024 * 1024;
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)'a');
        using var left = new MemoryStream(bytes);
        using var right = new MemoryStream((byte[])bytes.Clone());
        right.Position = length - 1;
        right.WriteByte((byte)'b');
        string a = CaptureDigests.Compute(left), b = CaptureDigests.Compute(right);

        foreach (bool text in new[] { false, true })
        {
            var baseline = RecordComparison.CompareStream(left, right, text);
            Assert.True(baseline.ContentChanged);
            Assert.Equal(length, left.Position);
            left.Position = right.Position = 0;
            using var before = new RecordComparison.Capture(left, a);
            using var after = new RecordComparison.Capture(right, b);
            var result = RecordComparison.Scan(before, after, text, byteDiff: false);
            Assert.Equal(baseline, result);
            Assert.Equal(text ? 65536 : 0, left.Position);
            Assert.Equal(left.Position, right.Position);
            before.Verify();
            after.Verify();
            Assert.Equal(length, left.Position);
            Assert.Equal(length, right.Position);
            left.Position = right.Position = 0;
        }

        // 模拟摘要碰撞和 v1 混用，均不能跳过最终字节比较。
        using var first = new RecordComparison.Capture(left, a);
        using var second = new RecordComparison.Capture(right, a);
        Assert.True(RecordComparison.Scan(first, second, false, false).ContentChanged);
        Assert.Equal("invalid_record", Assert.Throws<RunxException>(second.Verify).Code);
        left.Position = right.Position = 0;
        Assert.True(RecordComparison.CompareStream(left, right, false, null, b).ContentChanged);
        Assert.Equal(length, right.Position);

        left.Position = right.Position = 0;
        Assert.Equal("invalid_record", Assert.Throws<RunxException>(() =>
            RecordComparison.CompareStream(left, right, true, null, a, true)).Code);
    }

    [Fact]
    public void EarlyDifference_StillChecksLongerTailAndRejectsTruncation()
    {
        using var left = new MemoryStream(new byte[] { 1 });
        using var right = new MemoryStream(new byte[131073]);
        string digest = CaptureDigests.Compute(right);
        right.Position = right.Length - 1;
        right.WriteByte(2);
        foreach (bool text in new[] { true, false })
        foreach (bool bytes in new[] { true, false })
        {
            left.Position = right.Position = 0;
            var error = Assert.Throws<RunxException>(() =>
                RecordComparison.CompareStream(left, right, text, null, digest, bytes));
            Assert.Equal("invalid_record", error.Code);
            Assert.Equal(right.Length, right.Position);
        }

        left.Position = 0;
        using var truncated = new TruncatedStream();
        Assert.Throws<EndOfStreamException>(() =>
            RecordComparison.CompareStream(left, truncated, false, null, digest, true));
    }

    private sealed class TruncatedStream() : MemoryStream(new byte[65536])
    {
        public override long Length => 131073;
    }
}
