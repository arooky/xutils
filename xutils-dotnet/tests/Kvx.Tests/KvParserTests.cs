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
    public void CrOnly_SameAsLf()
    {
        KvDocument lf = KvParser.Parse("A=1\nB=2\n");
        KvDocument cr = KvParser.Parse("A=1\rB=2\r");
        Assert.Equal(lf.Keys, cr.Keys);
        Assert.Equal("2", cr.Find("B")!.Value);
        Assert.Equal(2, cr.Find("B")!.Line);
    }

    [Fact]
    public void KeysAreCaseSensitive()
    {
        KvDocument doc = KvParser.Parse("Host=1\nhost=2\nHost=3\n");
        Assert.Equal(["Host", "host"], doc.Keys);
        Assert.Equal("3", doc.Find("Host")!.Value);
        Assert.Equal(2, doc.Find("Host")!.Occurrences);
        Assert.Equal("2", doc.Find("host")!.Value);
        Assert.Null(doc.Find("HOST"));
    }

    [Fact]
    public void EmptyValue_IsPresent()
    {
        KvDocument doc = KvParser.Parse("EMPTY=\nQUOTED=\"\"\n");
        Assert.Equal("", doc.Find("EMPTY")!.Value);
        Assert.Equal("", doc.Find("QUOTED")!.Value);
        Assert.Null(doc.Find("MISSING"));
    }

    [Fact]
    public void EscapesAreNotExpanded()
    {
        KvDocument doc = KvParser.Parse("A=\"hi\\n\"\n");
        Assert.Equal("hi\\n", doc.Find("A")!.Value);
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
    public void IniSection_QualifiesKeys()
    {
        KvDocument doc = KvParser.Parse("""
            GLOBAL=1
            [database]
            host=localhost
            port=1433
            [auth]
            token=s3cret
            """);
        Assert.Equal(["GLOBAL", "database.host", "database.port", "auth.token"], doc.Keys);
        Assert.Equal("", doc.Find("GLOBAL")!.Section);
        Assert.Equal("database", doc.Find("database.host")!.Section);
        Assert.Equal("localhost", doc.Find("database.host")!.Value);
        Assert.Equal("s3cret", doc.Find("auth.token")!.Value);
        Assert.Null(doc.Find("host"));
    }

    [Fact]
    public void IniSection_SameLocalKeyInDifferentSections_AreDistinct()
    {
        KvDocument doc = KvParser.Parse("[a]\nx=1\n[b]\nx=2\n");
        Assert.Equal(["a.x", "b.x"], doc.Keys);
        Assert.Equal("1", doc.Find("a.x")!.Value);
        Assert.Equal("2", doc.Find("b.x")!.Value);
        Assert.Equal(0, doc.DuplicateCount);
    }

    [Fact]
    public void IniSection_RepeatHeader_LastWriteWins()
    {
        KvDocument doc = KvParser.Parse("[db]\nhost=1\n[other]\nfoo=x\n[db]\nhost=2\n");
        Assert.Equal(["db.host", "other.foo"], doc.Keys);
        Assert.Equal("2", doc.Find("db.host")!.Value);
        Assert.Equal(2, doc.Find("db.host")!.Occurrences);
        Assert.Equal(1, doc.DuplicateCount);
    }

    [Fact]
    public void IniSection_InnerWhitespaceTrimmed()
    {
        KvDocument doc = KvParser.Parse("[ database ]\nhost=localhost\n");
        Assert.Equal("database", doc.Find("database.host")!.Section);
    }

    [Fact]
    public void GlobalDottedKey_AndSectionLocal_ShareQualifiedName()
    {
        KvDocument doc = KvParser.Parse("foo.bar=1\n[foo]\nbar=2\n");
        Assert.Equal(["foo.bar"], doc.Keys);
        Assert.Equal("2", doc.Find("foo.bar")!.Value);
        Assert.Equal("foo", doc.Find("foo.bar")!.Section);
        Assert.Equal(2, doc.Find("foo.bar")!.Occurrences);
    }

    [Theory]
    [InlineData("[]\nA=1\n")]
    [InlineData("[unclosed\nA=1\n")]
    [InlineData("[bad name]\nA=1\n")]
    [InlineData("[sec] trailing\nA=1\n")]
    [InlineData("[[array]]\nA=1\n")]
    public void InvalidSectionHeader_ThrowsInvalidLine(string text)
    {
        KvxException ex = Assert.Throws<KvxException>(() => KvParser.Parse(text));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void Qualify_EmptySection_IsLocalKey()
        => Assert.Equal("host", KvParser.Qualify("", "host"));

    [Fact]
    public void Qualify_JoinsWithDot()
        => Assert.Equal("database.host", KvParser.Qualify("database", "host"));

    [Fact]
    public void InvalidKey_Throws()
    {
        KvxException ex = Assert.Throws<KvxException>(() => KvParser.Parse("bad key=1\n"));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Equal("invalid line 1: invalid key", ex.Message);
        Assert.DoesNotContain("bad key", ex.Message);
    }

    [Fact]
    public void InvalidKeyAndSection_DoNotEchoRawText()
    {
        const string secret = "synthetic-secret";
        KvxException key = Assert.Throws<KvxException>(() => KvParser.Parse($"x {secret}=1\n"));
        Assert.Equal("invalid line 1: invalid key", key.Message);
        Assert.DoesNotContain(secret, key.Message);

        KvxException section = Assert.Throws<KvxException>(() => KvParser.Parse($"[PASSWORD={secret}]\n"));
        Assert.Equal("invalid line 1: invalid section", section.Message);
        Assert.DoesNotContain(secret, section.Message);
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
