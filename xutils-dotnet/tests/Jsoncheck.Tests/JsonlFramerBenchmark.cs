using System.Diagnostics;
using Xunit.Abstractions;

namespace Jsoncheck.Tests;

/// <summary>用 --filter 按方法分别启动 testhost，并用 --logger "console;verbosity=detailed" 保留测量。</summary>
public class JsonlFramerBenchmark(ITestOutputHelper output)
{
    [Fact]
    public void ShortLines() => Measure(500_000, 63);

    [Fact]
    public void LongLines() => Measure(512, 65537);

    private void Measure(int lines, int length)
    {
        byte[] input = new byte[lines * (length + 2)];
        byte[] content = new byte[length];
        content.AsSpan().Fill((byte)'x');
        content[0] = content[^1] = (byte)'"';
        for (int i = 0; i < lines; i++)
        {
            int start = i * (length + 2);
            content.CopyTo(input, start);
            "\r\n"u8.CopyTo(input.AsSpan(start + length));
        }

        using var stream = new MemoryStream(input, writable: false);
        // 独立核对每一条，计时段只累计行数和长度，不含输入构造、断言及字节对照。
        long expected = 0;
        foreach (var frame in JsonlFramer.Read(stream))
        {
            Assert.Equal(++expected, frame.RecordLine);
            Assert.True(frame.Content.AsSpan().SequenceEqual(content));
        }
        Assert.Equal(lines, expected);
        for (int trial = 1; trial <= 5; trial++)
        {
            stream.Position = 0;
            long count = 0, bytes = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            long timestamp = Stopwatch.GetTimestamp();
            foreach (var frame in JsonlFramer.Read(stream))
            {
                count++;
                bytes += frame.Content.Length;
            }
            var elapsed = Stopwatch.GetElapsedTime(timestamp);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            using var process = Process.GetCurrentProcess();
            Assert.Equal(lines, count);
            Assert.Equal((long)lines * length, bytes);
            output.WriteLine($"分帧 轮次={trial} 行数={lines} 行长={length} MiB/s={input.Length / 1048576d / elapsed.TotalSeconds:F2} 线程分配字节={allocated} 进程峰值字节={process.PeakWorkingSet64}");
        }
    }
}
