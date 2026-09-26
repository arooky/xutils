using Kvx;

namespace Kvx.Tests;

/// <summary>TOML 子集纯函数测试（设计文档 §2.4.1）。零 I/O。</summary>
public class TomlParserTests
{
    [Fact]
    public void Empty_YieldsZeroKeys()
    {
        KvDocument doc = TomlParser.Parse("");
        Assert.Empty(doc.Entries);
        Assert.Equal(0, doc.DuplicateCount);
    }

    [Fact]
    public void HashCommentsAndBlanks_Skipped()
    {
        KvDocument doc = TomlParser.Parse("""
            # hash

            foo = 1
            """);
        Assert.Equal(["foo"], doc.Keys);
        Assert.Equal("1", doc.Find("foo")!.Value);
    }

    [Fact]
    public void Table_QualifiesKeys_ScalarsAreStrings()
    {
        KvDocument doc = TomlParser.Parse("""
            [database]
            host = "localhost"
            port = 1433
            enabled = true
            ratio = 1.5
            """);
        Assert.Equal(["database.host", "database.port", "database.enabled", "database.ratio"], doc.Keys);
        Assert.Equal("database", doc.Find("database.host")!.Section);
        Assert.Equal("localhost", doc.Find("database.host")!.Value);
        Assert.Equal("1433", doc.Find("database.port")!.Value);
        Assert.Equal("true", doc.Find("database.enabled")!.Value);
        Assert.Equal("1.5", doc.Find("database.ratio")!.Value);
    }

    [Fact]
    public void BoolFalse_AndNegativeInt_KeepLiteral()
    {
        KvDocument doc = TomlParser.Parse("ok = false\ncount = -7\nzero = 0\n");
        Assert.Equal("false", doc.Find("ok")!.Value);
        Assert.Equal("-7", doc.Find("count")!.Value);
        Assert.Equal("0", doc.Find("zero")!.Value);
    }

    [Fact]
    public void FloatExponent_KeepsLiteralToken()
    {
        KvDocument doc = TomlParser.Parse("a = 5e-2\nb = 1.0\n");
        Assert.Equal("5e-2", doc.Find("a")!.Value);
        Assert.Equal("1.0", doc.Find("b")!.Value);
    }

    [Fact]
    public void BasicAndLiteralStrings()
    {
        KvDocument doc = TomlParser.Parse("a = \"hi\\n\"\nb = 'x'\nc = \"\"\n");
        Assert.Equal("hi\n", doc.Find("a")!.Value);
        Assert.Equal("x", doc.Find("b")!.Value);
        Assert.Equal("", doc.Find("c")!.Value);
    }

    [Fact]
    public void Duplicate_LastWins()
    {
        KvDocument doc = TomlParser.Parse("RETRY = 1\nOTHER = \"x\"\nRETRY = 2\n");
        Assert.Equal(["RETRY", "OTHER"], doc.Keys);
        Assert.Equal("2", doc.Find("RETRY")!.Value);
        Assert.Equal(2, doc.Find("RETRY")!.Occurrences);
    }

    [Fact]
    public void Crlf_SameAsLf()
    {
        KvDocument lf = TomlParser.Parse("A = 1\nB = 2\n");
        KvDocument crlf = TomlParser.Parse("A = 1\r\nB = 2\r\n");
        Assert.Equal(lf.Keys, crlf.Keys);
        Assert.Equal(lf.Find("B")!.Value, crlf.Find("B")!.Value);
    }

    [Fact]
    public void CrOnly_SameAsLf()
    {
        KvDocument cr = TomlParser.Parse("A = 1\rB = 2\r");
        Assert.Equal(["A", "B"], cr.Keys);
        Assert.Equal("2", cr.Find("B")!.Value);
        Assert.Equal(2, cr.Find("B")!.Line);
    }

    [Fact]
    public void KeysAreCaseSensitive_EmptyStringIsPresent()
    {
        KvDocument doc = TomlParser.Parse("Host = 1\nhost = 2\nempty = \"\"\n");
        Assert.Equal(["Host", "host", "empty"], doc.Keys);
        Assert.Equal("1", doc.Find("Host")!.Value);
        Assert.Equal("2", doc.Find("host")!.Value);
        Assert.Null(doc.Find("HOST"));
        Assert.Equal("", doc.Find("empty")!.Value);
    }

    [Fact]
    public void NegativeZero_AndExponent_KeepLiteral()
    {
        KvDocument doc = TomlParser.Parse("n = -0\nr = 1e+2\n");
        Assert.Equal("-0", doc.Find("n")!.Value);
        Assert.Equal("1e+2", doc.Find("r")!.Value);
    }

    [Fact]
    public void RepeatTable_LastWins_KeepsFirstSeenOrder()
    {
        KvDocument doc = TomlParser.Parse("[a]\nx = 1\n[b]\nx = 2\n[a]\nx = 3\n");
        Assert.Equal(["a.x", "b.x"], doc.Keys);
        Assert.Equal("3", doc.Find("a.x")!.Value);
        Assert.Equal("a", doc.Find("a.x")!.Section);
        Assert.Equal(2, doc.Find("a.x")!.Occurrences);
        Assert.Equal(1, doc.DuplicateCount);
    }

    [Fact]
    public void ChineseString_Preserved()
    {
        KvDocument doc = TomlParser.Parse("GREETING = \"你好\"\n");
        Assert.Equal("你好", doc.Find("GREETING")!.Value);
    }

    [Fact]
    public void ColonSeparator_IsInvalid()
    {
        KvxException ex = Assert.Throws<KvxException>(() => TomlParser.Parse("A: 1\n"));
        Assert.Equal("invalid_line", ex.Code);
    }

    [Fact]
    public void BareString_IsInvalid()
    {
        KvxException ex = Assert.Throws<KvxException>(() => TomlParser.Parse("host = localhost\n"));
        Assert.Equal("invalid_line", ex.Code);
    }

    [Theory]
    [InlineData("[[array]]\nA = 1\n")]
    [InlineData("a.b = 1\n")]
    [InlineData("[a.b]\nhost = 1\n")]
    [InlineData("obj = { a = 1 }\n")]
    [InlineData("nums = [1, 2]\n")]
    [InlineData("A = True\n")]
    [InlineData("A = +1\n")]
    [InlineData("A = 01\n")]
    [InlineData("A = 1 # inline\n")]
    [InlineData("; not a comment\nA = 1\n")]
    [InlineData("msg = \"\"\"hi\"\"\"\n")]
    [InlineData("msg = '''hi'''\n")]
    [InlineData("d = 1979-05-27T07:32:00Z\n")]
    [InlineData("\"host\" = 1\n")]
    [InlineData("export host = 1\n")]
    [InlineData("a = inf\n")]
    [InlineData("a = nan\n")]
    [InlineData("a = +1.0\n")]
    [InlineData("a = .5\n")]
    [InlineData("a = 1.\n")]
    [InlineData("! not a comment\nA = 1\n")]
    public void RejectedForms_ThrowInvalidLine(string text)
    {
        KvxException ex = Assert.Throws<KvxException>(() => TomlParser.Parse(text));
        Assert.Equal("invalid_line", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void InvalidKeyAndTable_DoNotEchoRawText()
    {
        const string secret = "synthetic-secret";
        KvxException key = Assert.Throws<KvxException>(() => TomlParser.Parse($"x {secret} = 1\n"));
        Assert.Equal("invalid line 1: invalid key", key.Message);
        Assert.DoesNotContain(secret, key.Message);

        KvxException table = Assert.Throws<KvxException>(() => TomlParser.Parse($"[PASSWORD={secret}]\n"));
        Assert.Equal("invalid line 1: invalid table", table.Message);
        Assert.DoesNotContain(secret, table.Message);
    }

    [Theory]
    [InlineData("host", true)]
    [InlineData("DB_HOST", true)]
    [InlineData("a-b", true)]
    [InlineData("a.b", false)]
    [InlineData("1abc", false)]
    [InlineData("bad name", false)]
    [InlineData("", false)]
    public void NamePattern(string name, bool expected)
        => Assert.Equal(expected, TomlParser.IsValidName(name));
}
