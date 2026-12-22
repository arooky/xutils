using Xunit.Abstractions;

namespace Runx.Tests;

public class ComparisonReadTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("开头")]
    [InlineData("末尾")]
    [InlineData("相同")]
    [InlineData("损坏")]
    public void ReadAndAllocationBudget(string scenario)
    {
        const int length = 4 * 1024 * 1024;
        byte[] a = new byte[length];
        Array.Fill(a, (byte)'a');
        byte[] b = (byte[])a.Clone();
        if (scenario != "相同") b[scenario == "末尾" ? length - 1 : 0] = (byte)'b';
        using var left = new Meter(a);
        using var right = new Meter(b);
        string first = CaptureDigests.Compute(left), second = CaptureDigests.Compute(right);
        if (scenario == "损坏") b[^1]++;

        StreamDifference? Compare()
        {
            try
            {
                return RecordComparison.CompareStream(left, right, true, first, second, byteDiff: true);
            }
            catch (RunxException e) when (e.Code == "invalid_record") { return null; }
        }

        Compare();
        left.Reset();
        right.Reset();
        long start = GC.GetAllocatedBytesForCurrentThread();
        var result = Compare();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"{scenario}，每侧 {length} 字节，合计读取 {left.ReadBytes + right.ReadBytes} 字节，线程分配 {allocated} 字节");
        if (scenario == "损坏") Assert.Null(result);
        else
        {
            Assert.NotNull(result);
            Assert.Equal(scenario != "相同", result.ContentChanged);
            long? expected = scenario switch { "开头" => 0, "末尾" => length - 1, _ => null };
            Assert.Equal(expected, result.ByteDiff!.FirstChangedOffset);
            Assert.Equal(scenario == "开头" ? "different" : "prefix_equal", result.TextDiff!.Status);
        }
        Assert.Equal(length, left.ReadBytes);
        Assert.Equal(length, right.ReadBytes);
        Assert.InRange(allocated, 0, 256 * 1024);
    }

    private sealed class Meter(byte[] bytes) : MemoryStream(bytes, 0, bytes.Length, false, true)
    {
        internal long ReadBytes { get; private set; }
        public void Reset() { Position = 0; ReadBytes = 0; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = base.Read(buffer, offset, count);
            ReadBytes += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(Length - Position, buffer.Length);
            GetBuffer().AsSpan((int)Position, n).CopyTo(buffer);
            Position += n;
            ReadBytes += n;
            return n;
        }
    }
}
