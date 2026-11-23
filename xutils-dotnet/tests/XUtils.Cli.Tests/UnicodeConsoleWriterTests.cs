using System.Text;

namespace XUtils.Cli.Tests;

/// <summary>真实屏幕门禁之外，冻结 Unicode 字符边界与部分写入/失败的行为。</summary>
public class UnicodeConsoleWriterTests
{
    [Fact]
    public void LongText_DoesNotSplitSurrogateAtChunkBoundary()
    {
        string text = new string('中', 16 * 1024 - 1) + "😀" + new string('文', 20 * 1024);
        var chunks = new List<string>();
        using var writer = new StandardStreams.UnicodeConsoleWriter(value =>
        {
            chunks.Add(value.ToString());
            Assert.InRange(value.Length, 1, 16 * 1024);
            Assert.False(char.IsHighSurrogate(value[^1]));
            Assert.False(char.IsLowSurrogate(value[0]));
            return (uint)value.Length;
        });
        writer.Write(text);
        Assert.Equal(text, string.Concat(chunks));
        Assert.True(chunks.Count >= 3);
    }

    [Fact]
    public void SeparateCharacters_KeepNonBmpPairTogether()
    {
        var chunks = new List<string>();
        using var writer = new StandardStreams.UnicodeConsoleWriter(value =>
        {
            Assert.False(char.IsHighSurrogate(value[^1]));
            Assert.False(char.IsLowSurrogate(value[0]));
            chunks.Add(value.ToString()); return (uint)value.Length;
        });
        writer.Write('\uD83D');
        writer.Write((string?)null);
        writer.Write(ReadOnlySpan<char>.Empty);
        Assert.Empty(chunks);
        writer.Write('\uDE00');
        writer.Flush();
        Assert.Equal(["😀"], chunks);
    }

    [Fact]
    public void PartialWrites_RetryWithoutDroppingCharacters()
    {
        var output = new StringBuilder();
        using var writer = new StandardStreams.UnicodeConsoleWriter(value =>
        {
            int count = Math.Min(2, value.Length);
            output.Append(value[..count]); return (uint)count;
        });
        writer.Write("中文😀后续");
        Assert.Equal("中文😀后续", output.ToString());
    }

    [Fact]
    public void PartialWriteInsideSurrogatePair_FailsWithoutSubmittingOrphanLowSurrogate()
    {
        int calls = 0;
        using var writer = new StandardStreams.UnicodeConsoleWriter(value =>
        {
            calls++;
            Assert.Equal("😀后续", value.ToString());
            return 1;
        });
        Assert.Throws<IOException>(() => writer.Write("😀后续"));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(100u)]
    public void InvalidProgress_Fails(uint count)
    {
        using var writer = new StandardStreams.UnicodeConsoleWriter(_ => count);
        Assert.Throws<IOException>(() => writer.Write("中文"));
    }

    [Fact]
    public void HandleFailure_IsNotSwallowed()
    {
        var expected = new IOException("合成句柄失败");
        using var writer = new StandardStreams.UnicodeConsoleWriter(_ => throw expected);
        Assert.Same(expected, Assert.Throws<IOException>(() => writer.Write("中文")));
    }
}
