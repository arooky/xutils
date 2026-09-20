namespace Envx.Tests;

/// <summary>KEY=VALUE 解析纯函数测试（零 I/O）。</summary>
public class EnvFileParserTests
{
    [Fact]
    public void SkipsCommentsAndEmptyLines()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("# hello\n\nFOO=bar\n  \n# trailing\n");
        Assert.Single(map);
        Assert.Equal("bar", map["FOO"]);
    }

    [Fact]
    public void LastWriteWins()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("FOO=one\nFOO=two\n");
        Assert.Equal("two", map["FOO"]);
        Assert.Single(map);
    }

    [Fact]
    public void PreservesValueWhitespaceAndHash()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("FOO= bar # not comment\n");
        Assert.Equal(" bar # not comment", map["FOO"]);
    }

    [Fact]
    public void TrimsKeyKeepsEqualsSplit()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("  KEY  =value\n");
        Assert.Equal("value", map["KEY"]);
    }

    [Fact]
    public void EmptyValueIsSet()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("EMPTY=\n");
        Assert.Equal("", map["EMPTY"]);
    }

    [Fact]
    public void CrlfLines()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("A=1\r\nB=2\r\n");
        Assert.Equal("1", map["A"]);
        Assert.Equal("2", map["B"]);
    }

    [Fact]
    public void ExportPrefix_IsInvalidLine()
    {
        EnvxException ex = Assert.Throws<EnvxException>(() => EnvFileParser.Parse("export FOO=bar\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Contains("export prefix", ex.Message);
        Assert.Contains("line 1", ex.Message);
    }

    [Fact]
    public void ExportAsKey_IsValid()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("export=1\n");
        Assert.Equal("1", map["export"]);
    }

    [Fact]
    public void MissingEquals_IsInvalidLine()
    {
        EnvxException ex = Assert.Throws<EnvxException>(() => EnvFileParser.Parse("FOO\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Contains("missing '='", ex.Message);
    }

    [Fact]
    public void EmptyKey_IsInvalidLine()
    {
        EnvxException ex = Assert.Throws<EnvxException>(() => EnvFileParser.Parse("=bar\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Contains("empty key", ex.Message);
    }

    [Fact]
    public void StartsWithExportPrefix_DetectsSpaceAndTab()
    {
        Assert.True(EnvFileParser.StartsWithExportPrefix("export FOO=bar"));
        Assert.True(EnvFileParser.StartsWithExportPrefix("export\tFOO=bar"));
        Assert.False(EnvFileParser.StartsWithExportPrefix("export=1"));
        Assert.False(EnvFileParser.StartsWithExportPrefix("EXPORT FOO=bar"));
        Assert.False(EnvFileParser.StartsWithExportPrefix("FOO=bar"));
    }

    [Fact]
    public void LookupIsOrdinalCaseSensitive()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("FOO=bar\nfoo=baz\n");
        Assert.Equal("bar", map["FOO"]);
        Assert.Equal("baz", map["foo"]);
        Assert.False(map.ContainsKey("Foo"));
    }
}
