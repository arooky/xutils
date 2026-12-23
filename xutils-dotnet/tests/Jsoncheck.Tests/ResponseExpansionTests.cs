using System.Text;

namespace Jsoncheck.Tests;

/// <summary>用可计数输入核对七款工具共用的展开边界。各工具另外验证实际命令行。</summary>
public sealed class ResponseExpansionTests
{
    private sealed class Probe(Func<string, Stream> open)
        : XUtils.Cli.ResponseExpansion<JsoncheckException>(open, JsoncheckException.Usage)
    {
        internal string[] Expand(string path)
        {
            Assert.True(Replace(path, out var tokens, out var error), error);
            return tokens!.ToArray();
        }

        internal string Reject(string path)
        {
            Assert.False(Replace(path, out var tokens, out var error));
            Assert.Null(tokens);
            return Assert.IsType<string>(error);
        }
    }

    private static Stream Text(string content) => new MemoryStream(Encoding.UTF8.GetBytes(content));

    [Fact]
    public void TokenBudgetIncludesRepeatedTopLevelAndNestedReplacements()
    {
        var probe = new Probe(path => Path.GetFileName(path) == "nested" ? Text("@leaf x") :
            Text(string.Concat(Enumerable.Repeat("v ", 32766))));
        Assert.Equal(32767, probe.Expand("nested").Length);
        Assert.Equal(32767, probe.Expand("nested").Length);
        Assert.Contains("65536", probe.Reject("nested"));
        Assert.Equal(2, probe.FileReadCount);
        Assert.Contains("65536", new Probe(_ => Text(string.Concat(
            Enumerable.Repeat("v ", 65537)))).Reject("over"));
    }

    [Fact]
    public void ByteBudgetCountsCommentsBomAndRepeatedReferences()
    {
        byte[] input = new byte[4 * 1024 * 1024];
        "\uFEFF#"u8.CopyTo(input);
        var probe = new Probe(_ => new MemoryStream(input));
        Assert.Empty(probe.Expand("a"));
        Assert.Empty(probe.Expand("a"));
        Assert.Contains("8 MiB", probe.Reject("a"));
        Assert.Equal(1, probe.FileReadCount);
    }

    private sealed class GrowingInput : MemoryStream
    {
        public override long Length => 0;
        internal int ReadCount { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            buffer.Fill((byte)' ');
            ReadCount += buffer.Length;
            Assert.True(ReadCount <= 8 * 1024 * 1024 + 1);
            return buffer.Length;
        }
    }

    [Fact]
    public void LengthDoesNotReplaceActualReadBudget()
    {
        using var input = new GrowingInput();
        var probe = new Probe(_ => input);
        Assert.Contains("8 MiB", probe.Reject("growing"));
        Assert.Equal(8 * 1024 * 1024 + 1, input.ReadCount);
        Assert.Equal(0, probe.FileReadCount);
    }

    [Fact]
    public void EmptyFilesAndCacheHitsCountTowardWorkBudget()
    {
        var probe = new Probe(path => Path.GetFileName(path) == "nested" ?
            Text(string.Concat(Enumerable.Repeat("@empty ", 2047))) : Text(""));
        Assert.Empty(probe.Expand("nested"));
        Assert.Empty(probe.Expand("nested"));
        Assert.Contains("4096", probe.Reject("empty"));
        Assert.Equal(2, probe.FileReadCount);
    }

    [Fact]
    public void ChangedInputUsesOneSnapshotPerPathPerInvocation()
    {
        int opens = 0;
        Stream Open(string path) => Text((++opens).ToString(System.Globalization.CultureInfo.InvariantCulture));
        var probe = new Probe(Open);
        Assert.Equal("1", Assert.Single(probe.Expand("file")));
        Assert.Equal("1", Assert.Single(probe.Expand("./file")));
        Assert.Equal("2", Assert.Single(probe.Expand("FILE")));
        Assert.Equal("3", Assert.Single(new Probe(Open).Expand("file")));
        Assert.Equal(3, opens);
    }

    [Fact]
    public void EmbeddedNullNeverOpensTruncatedFile()
    {
        var probe = new Probe(_ => throw new InvalidOperationException("不应打开"));
        Assert.Contains("无法读取", probe.Reject("existing\0suffix"));
    }
}
