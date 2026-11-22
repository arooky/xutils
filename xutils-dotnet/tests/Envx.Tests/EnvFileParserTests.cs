namespace Envx.Tests;

/// <summary>KEY=VALUE 解析纯函数测试（零 I/O）。</summary>
public class EnvFileParserTests
{
    // 契约按 trim 识别空行与整行注释；值仍须逐字符保留。
    [Theory]
    [InlineData("\u2003")]
    [InlineData("\u00a0")]
    [InlineData("\v\f")]
    public void UnicodeWhitespace_BlankAndComment_PreserveValues(string whitespace)
    {
        var map = EnvFileParser.Parse(whitespace + "\n" + whitespace + "# comment\nFOO=" + whitespace + "value" + whitespace + "\n");
        Assert.Single(map);
        Assert.Equal(whitespace + "value" + whitespace, map["FOO"]);
        Assert.Throws<EnvxException>(() => EnvFileParser.Parse(whitespace + "BAD-LINE\n"));
    }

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

    [Fact]
    public void EmptyText_IsEmptyMap()
    {
        Assert.Empty(EnvFileParser.Parse(""));
        Assert.Empty(EnvFileParser.Parse("\n\r\n\r"));
        Assert.Empty(EnvFileParser.Parse("# only\n\n  \n\t\n"));
    }

    [Fact]
    public void CrLines()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("A=1\rB=2\r");
        Assert.Equal("1", map["A"]);
        Assert.Equal("2", map["B"]);
    }

    [Fact]
    public void KeepsQuotesEqualsWhitespaceAndDoesNotExpand()
    {
        Dictionary<string, string> map = EnvFileParser.Parse(
            "Q=\"hello world\"\nE=a=b=c\nD=$HOME\nP=%PATH%\nZ=你好\nS=   \nT= bar # not comment\n");
        Assert.Equal("\"hello world\"", map["Q"]);
        Assert.Equal("a=b=c", map["E"]);
        Assert.Equal("$HOME", map["D"]);
        Assert.Equal("%PATH%", map["P"]);
        Assert.Equal("你好", map["Z"]);
        Assert.Equal("   ", map["S"]);
        Assert.Equal(" bar # not comment", map["T"]);
    }

    [Fact]
    public void CommentAndExport_RespectLeadingSpaceOrTab()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("  # comment\n\texport=1\n");
        Assert.Equal("1", map["export"]);
        Assert.Single(map);

        EnvxException ex = Assert.Throws<EnvxException>(() => EnvFileParser.Parse(" \texport FOO=1\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Contains("line 1", ex.Message);
        Assert.DoesNotContain("FOO=1", ex.Message);
    }

    [Fact]
    public void FirstIllegalLine_ReportsThatLineOnly()
    {
        EnvxException ex = Assert.Throws<EnvxException>(() => EnvFileParser.Parse("OK=1\n\nSECRET_SHOULD_NOT_ECHO\nLATER=2\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Contains("line 3", ex.Message);
        Assert.Contains("missing '='", ex.Message);
        Assert.DoesNotContain("SECRET_SHOULD_NOT_ECHO", ex.Message);
        Assert.DoesNotContain("LATER", ex.Message);
    }

    [Fact]
    public void DuplicateKeys_LastWinsAndCaseStaysDistinct()
    {
        Dictionary<string, string> map = EnvFileParser.Parse("FOO=one\nfoo=lower\nFOO=two\n");
        Assert.Equal(2, map.Count);
        Assert.Equal("two", map["FOO"]);
        Assert.Equal("lower", map["foo"]);
    }
}
