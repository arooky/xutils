using System.Text;

namespace Pathx.Tests;

public class PathRecordsTests
{
    private sealed class Fragmented(byte[] data, int size) : MemoryStream(data)
    {
        public override int Read(Span<byte> span) => base.Read(span[..Math.Min(size, span.Length)]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(16384)]
    public void SplitRecordsHandleCrLfAndBadSequences(int size)
    {
        byte[] data = [.. Encoding.UTF8.GetBytes("甲😀\r\n\r合法\uFFFD\n"), 0xc0, 0xaf, 13, 10, 65, 10, 0xf0];
        using var stream = new Fragmented(data, size);
        Assert.Equal(new string?[] { "甲😀", "", "合法\uFFFD", null, "A", null }, PathRecords.Read(stream, false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(16384)]
    public void ZeroOnlySplitsAtNulAndPreservesTail(int size)
    {
        byte[] data = [.. Encoding.UTF8.GetBytes("\uFEFF甲\r\n\0\0"), 0xff, 0, 65, 0, 66];
        using var stream = new Fragmented(data, size);
        Assert.Equal(new string?[] { "\uFEFF甲\r\n", "", null, "A", "B" }, PathRecords.Read(stream, true));
    }

    [Fact]
    public void DashInNormalizedZeroListIsAFile()
    {
        var result = CliRunner.Run("-\0./-\0a/../-\0", "normalize", "-", "--read0", "-0");
        Assert.Equal((0, "./-\0./-\0./-\0", ""), (result.Exit, result.StdOut, result.StdErr));
        Assert.Equal("-\0", CliRunner.Run("./-\0", "basename", "-", "--read0", "-0").StdOut);
        Assert.Equal("-\n", CliRunner.Run("./-\0", "normalize", "-", "--read0").StdOut);
    }
}
