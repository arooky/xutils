using System.Diagnostics;
using Xunit.Abstractions;

namespace Runx.Tests;

public class VerifiedStreamTests(ITestOutputHelper output)
{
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
