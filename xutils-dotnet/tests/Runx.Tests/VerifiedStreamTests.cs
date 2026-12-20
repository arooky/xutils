using System.Diagnostics;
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
            var diff = RecordComparison.CompareStream(left, right, text, first, second, byteDiff: true);
            Assert.Equal(expected, diff.ByteDiff!.FirstChangedOffset);
            Assert.Equal(expected.HasValue, diff.ContentChanged);
            Assert.Equal(text, diff.TextDiff != null);
            long bound = expected is long offset ? (offset / 65536 + 1) * 65536 : n;
            Assert.InRange(left.Position, 0, Math.Min(n, bound));
            Assert.InRange(right.Position, 0, Math.Min(m, bound));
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
            var result = RecordComparison.CompareStream(left, right, text, a, b);
            Assert.Equal(baseline, result);
            Assert.Equal(text ? 65536 : 0, left.Position);
            Assert.Equal(left.Position, right.Position);
            left.Position = right.Position = 0;
        }

        // 模拟摘要碰撞和 v1 混用，均不能跳过最终字节比较。
        Assert.True(RecordComparison.CompareStream(left, right, false, a, a).ContentChanged);
        left.Position = right.Position = 0;
        Assert.True(RecordComparison.CompareStream(left, right, false, null, b).ContentChanged);
        Assert.Equal(length, right.Position);

        // 同一对流，已经过 SHA-256 验证。只度量验证之后的第二次读取，不给整条命令设时限。
        foreach (bool reuse in new[] { false, true })
        {
            long read = 0;
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 8; i++)
            {
                left.Position = right.Position = 0;
                var result = RecordComparison.CompareStream(left, right, false, reuse ? a : null, reuse ? b : null);
                Assert.True(result.ContentChanged);
                read += left.Position + right.Position;
            }
            output.WriteLine($"末字节不同，复用已核验摘要={reuse}，8 轮比较读取 {read} 字节，{timer.Elapsed.TotalMilliseconds:F3} ms");
        }
    }
}
