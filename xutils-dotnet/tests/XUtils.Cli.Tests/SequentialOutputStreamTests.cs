using System.Text;
using XUtils.Cli;

namespace XUtils.Cli.Tests;

public class SequentialOutputStreamTests
{
    [Fact]
    public void ShortWrites_RetryOnlyRemainingBytes()
    {
        var result = new List<byte>();
        using var stream = new StandardStreams.SequentialOutputStream(bytes =>
        {
            int count = Math.Min(2, bytes.Length);
            result.AddRange(bytes[..count].ToArray());
            return count;
        });
        stream.Write(Encoding.UTF8.GetBytes("A中文😀C"));
        Assert.Equal("A中文😀C", Encoding.UTF8.GetString(result.ToArray()));
        Assert.False(stream.CanSeek);
        Assert.Throws<NotSupportedException>(() => stream.Position);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    public void InvalidProgress_Fails(int count)
    {
        using var stream = new StandardStreams.SequentialOutputStream(_ => count);
        Assert.Throws<IOException>(() => stream.Write(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void EmptyWrite_DoesNotCallBackend()
    {
        using var stream = new StandardStreams.SequentialOutputStream(_ => throw new InvalidOperationException());
        stream.Write(ReadOnlySpan<byte>.Empty);
    }

    [Fact]
    public void BackendFailure_PropagatesOriginalException()
    {
        var expected = new IOException("合成写入失败");
        using var stream = new StandardStreams.SequentialOutputStream(_ => throw expected);
        Assert.Same(expected, Assert.Throws<IOException>(() => stream.Write(new byte[] { 1 })));
    }
}
