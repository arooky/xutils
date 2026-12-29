using System.Text;

namespace Linex.Tests;

public sealed class StreamingTests
{
    private sealed class Fragmented(byte[] data, int fragment) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(fragment, count));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(17)]
    public void Stream_HandlesSplitBomUnicodeWordsAndNewlines(int fragment)
    {
        byte[] raw = Encoding.UTF8.GetBytes("\uFEFF🙂\t中\r\n \r\uFEFFz\n\n尾");
        using var input = new Fragmented(raw, fragment);
        var count = CommandRuntime.CountStream(input, "-", false, null, null, true)!.Value;
        Assert.Equal(new LineStats(5, 2, 3, 3, 5, LongestLine: 1), count.Stats);
        Assert.Equal(new TextMetrics(raw.Length, 12, 4), count.Metrics);
    }

    [Fact]
    public void Stream_PrefixTakesPriorityOverDecodingAndUsesByteOffsets()
    {
        byte[] raw = Encoding.UTF8.GetBytes("中" + new string('x', 8188) + "\0\0");
        using var input = new Fragmented(raw, 2);
        Assert.Null(CommandRuntime.CountStream(input, "a", true, null, null, false));
        raw[8191] = (byte)'x';
        input.Position = 0;
        Assert.Equal(8191, CommandRuntime.CountStream(input, "a", true, null, null, false)!.Value.Stats.Longest);
        raw[0] = 0xff;
        raw[8191] = 0;
        input.Position = 0;
        Assert.Null(CommandRuntime.CountStream(input, "a", true, null, null, false));
        input.Position = 0;
        var ex = Assert.Throws<LinexException>(() => CommandRuntime.CountStream(input, "a", false, null, null, false));
        Assert.Equal("invalid_encoding", ex.Code);
    }

    [Fact]
    public void Stream_RejectsLateInvalidSequenceWithoutPublishingHits()
    {
        var hits = new List<LongLineHit> { new("before", 1, 7) };
        foreach (byte[] suffix in new byte[][] { [0xff], [0xe2, 0x82], [0xf0, 0x9f, 0x99], [0xed, 0xa0, 0x80] })
        {
            using var input = new Fragmented([.. "long\r\n"u8, .. suffix], 1);
            var ex = Assert.Throws<LinexException>(() => CommandRuntime.CountStream(input, "bad", false, 1, hits, false));
            Assert.Equal("invalid_encoding", ex.Code);
            Assert.Equal("before", Assert.Single(hits).Path);
        }
    }

    private sealed class LongLine(int size) : Stream
    {
        private int left = size;
        public override int Read(byte[] buffer, int offset, int count)
        {
            int returned = Math.Min(left, count);
            buffer.AsSpan(offset, returned).Fill((byte)'x');
            left -= returned;
            return returned;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Stream_LargeSingleLineDoesNotAllocateItsContents()
    {
        const int bytes = 16 * 1024 * 1024;
        using var input = new LongLine(bytes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var count = CommandRuntime.CountStream(input, "-", false, null, null, true)!.Value;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024 * 1024, $"统计 16 MiB 单行分配了 {allocated} 字节");
        Assert.Equal(new LineStats(1, 0, 1, bytes, Bucket121Plus: 1, LongestLine: 1), count.Stats);
        Assert.Equal(new TextMetrics(bytes, bytes, 1), count.Metrics);
    }
}

public partial class CliTests
{
    [Fact]
    public void Stream_DirectorySkipsMalformedTailWithoutKeepingLongLines()
    {
        using var dir = new TempDir();
        dir.WriteBytes("bad.txt", [.. Encoding.UTF8.GetBytes(new string('x', 65535) + "\r\nabc"), 0xe2, 0x82]);
        string good = dir.Write("good.txt", "hello\n");
        var result = Run("--longer-than", "2", "--json", dir.Root);
        Assert.Equal(1, result.Exit);
        var report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal("invalid_encoding", report.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Equal(1, report.GetProperty("files").GetInt32());
        Assert.Equal(good, Assert.Single(report.GetProperty("hits").EnumerateArray()).GetProperty("path").GetString());
    }

    [Fact]
    public void Stream_PipeAndFileRespectBlockEdges()
    {
        using var dir = new TempDir();
        byte[] raw = Encoding.UTF8.GetBytes(new string('a', 65535) + "\r\n" + new string('b', 65533) + "🙂\r中");
        string file = dir.WriteBytes("data.txt", raw);
        Assert.Equal("3 0 3 65535\n", Run("-q", file).StdOut);
        var pipe = RunPipe(raw, "-", "--text-metrics", "--json");
        Assert.Equal(0, pipe.Exit);
        var report = Envelope(pipe.StdOut).GetProperty("result");
        Assert.Equal(3, report.GetProperty("lines").GetInt32());
        Assert.Equal(65535, report.GetProperty("longest").GetInt32());
        var metrics = report.GetProperty("metrics");
        Assert.Equal(raw.Length, metrics.GetProperty("bytes").GetInt32());
        Assert.Equal(131073, metrics.GetProperty("scalars").GetInt32());
        Assert.Equal(3, metrics.GetProperty("words").GetInt32());
    }
}
