using Kvx;

namespace Kvx.Tests;

public class KvParserTests
{
    [Fact]
    public void Empty_YieldsZeroKeys()
    {
        KvDocument doc = KvParser.Parse("");
        Assert.Empty(doc.Entries);
        Assert.Equal(0, doc.DuplicateCount);
    }

    [Fact]
    public void CommentsAndBlanks_Skipped()
    {
        KvDocument doc = KvParser.Parse("""
            # hash
            ! bang
            ; semi

            FOO=bar
            """);
        Assert.Equal(["FOO"], doc.Keys);
        Assert.Equal("bar", doc.Find("FOO")!.Value);
    }

    [Fact]
    public void EqualsAndColon_AndExportPrefix()
    {
        KvDocument doc = KvParser.Parse("A=1\nB:2\nexport C=3\n  export\tD=4\n");
        Assert.Equal("1", doc.Find("A")!.Value);
        Assert.Equal("2", doc.Find("B")!.Value);
        Assert.Equal("3", doc.Find("C")!.Value);
        Assert.Equal("4", doc.Find("D")!.Value);
    }

    [Fact]
    public void Duplicate_LastWins_PreservesFirstSeenOrder()
    {
        KvDocument doc = KvParser.Parse("RETRY=1\nOTHER=x\nRETRY=2\n");
        Assert.Equal(["RETRY", "OTHER"], doc.Keys);
        Assert.Equal("2", doc.Find("RETRY")!.Value);
        Assert.Equal(2, doc.Find("RETRY")!.Occurrences);
        Assert.Equal(3, doc.Find("RETRY")!.Line);
        Assert.Equal(1, doc.DuplicateCount);
    }

    [Fact]
    public void QuotedValue_UnwrapsOneLayer_KeepsTrailingSpace()
    {
        KvDocument doc = KvParser.Parse("A=\"hi\"\nB='x'\nC= trail \n");
        Assert.Equal("hi", doc.Find("A")!.Value);
        Assert.Equal("x", doc.Find("B")!.Value);
        Assert.Equal("trail ", doc.Find("C")!.Value);
    }

    [Fact]
    public void Crlf_SameAsLf()
    {
        KvDocument lf = KvParser.Parse("A=1\nB=2\n");
        KvDocument crlf = KvParser.Parse("A=1\r\nB=2\r\n");
        Assert.Equal(lf.Keys, crlf.Keys);
        Assert.Equal(lf.Find("B")!.Value, crlf.Find("B")!.Value);
    }

    [Fact]
    public void ChineseValue_Preserved()
    {
        KvDocument doc = KvParser.Parse("GREETING=你好\n");
        Assert.Equal("你好", doc.Find("GREETING")!.Value);
    }

    [Fact]
    public void MissingSeparator_ThrowsInvalidLine()
    {
        KvxException ex = Assert.Throws<KvxException>(() => KvParser.Parse("NOSEP\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Contains("line 1", ex.Message);
    }

    [Fact]
    public void IniSection_ThrowsInvalidLine()
    {
        KvxException ex = Assert.Throws<KvxException>(() => KvParser.Parse("[section]\nA=1\n"));
        Assert.Equal("invalid_line", ex.Code);
    }

    [Fact]
    public void InvalidKey_Throws()
    {
        KvxException ex = Assert.Throws<KvxException>(() => KvParser.Parse("bad key=1\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Contains("invalid key", ex.Message);
    }

    [Fact]
    public void NoInterpolation()
    {
        KvDocument doc = KvParser.Parse("A=${B}\n");
        Assert.Equal("${B}", doc.Find("A")!.Value);
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("_x", true)]
    [InlineData("DB_HOST", true)]
    [InlineData("a.b-c", true)]
    [InlineData("1abc", false)]
    [InlineData("bad key", false)]
    [InlineData("", false)]
    public void KeyPattern(string key, bool expected)
        => Assert.Equal(expected, KvParser.IsValidKey(key));
}
