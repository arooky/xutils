using System.Text;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>核心纯函数：语法、根类型、深度、行列定位（与 I/O 分离）。</summary>
public class JsonCheckerTests
{
    private static CheckResult Check(string json, string source = "in")
        => JsonChecker.Check(Encoding.UTF8.GetBytes(json), source);

    [Fact]
    public void Object_ReportsRootKindAndPropertyCount()
    {
        CheckResult r = Check("""{"name":"xutils","ok":true,"tags":["a"]}""");
        Assert.True(r.Valid);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(3, r.PropertyCount);
        Assert.Null(r.ElementCount);
        Assert.Equal(3, r.Depth);
        Assert.Equal(40, r.Bytes);
    }

    [Fact]
    public void Array_ReportsElementCount()
    {
        CheckResult r = Check("[1,2,3]");
        Assert.True(r.Valid);
        Assert.Equal("array", r.RootKind);
        Assert.Equal(3, r.ElementCount);
        Assert.Null(r.PropertyCount);
        Assert.Equal(2, r.Depth);
        Assert.Equal(7, r.Bytes);
    }

    [Theory]
    [InlineData("1", "number", 1)]
    [InlineData("true", "boolean", 1)]
    [InlineData("null", "null", 1)]
    [InlineData("\"hi\"", "string", 1)]
    [InlineData("{}", "object", 1)]
    [InlineData("[]", "array", 1)]
    [InlineData("[[]]", "array", 2)]
    public void DepthAndKind(string json, string kind, int depth)
    {
        CheckResult r = Check(json);
        Assert.True(r.Valid);
        Assert.Equal(kind, r.RootKind);
        Assert.Equal(depth, r.Depth);
    }

    [Fact]
    public void NestedObject_DepthIsThree()
    {
        CheckResult r = Check("""{"a":{"b":1}}""");
        Assert.True(r.Valid);
        Assert.Equal(3, r.Depth);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void UnicodeKeys_AreValid()
    {
        CheckResult r = Check("""{"中文":"值"}""");
        Assert.True(r.Valid);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void CrlfWhitespace_IsValid()
    {
        CheckResult r = Check("{\r\n  \"a\": 1\r\n}");
        Assert.True(r.Valid);
        Assert.Equal("object", r.RootKind);
    }

    [Fact]
    public void Utf8Bom_IsStrippedFromByteCount()
    {
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"a\":1}")];
        CheckResult r = JsonChecker.Check(withBom, "bom.json");
        Assert.True(r.Valid);
        Assert.Equal(7, r.Bytes);
    }

    [Fact]
    public void TrailingComma_IsInvalid()
    {
        CheckResult r = Check("{\"a\":1,}");
        Assert.False(r.Valid);
        Assert.NotNull(r.Line);
        Assert.NotNull(r.Column);
        Assert.False(string.IsNullOrWhiteSpace(r.Message));
    }

    [Fact]
    public void EmptyInput_IsInvalid()
    {
        CheckResult r = Check("");
        Assert.False(r.Valid);
        Assert.Equal(1, r.Line);
        Assert.Equal(1, r.Column);
    }

    [Fact]
    public void Comment_IsInvalid()
    {
        CheckResult r = Check("{\"a\":1 /* no */}");
        Assert.False(r.Valid);
    }

    [Fact]
    public void TrailingValue_IsInvalid()
    {
        CheckResult r = Check("{\"a\":1}{\"b\":2}");
        Assert.False(r.Valid);
    }

    [Fact]
    public void InvalidUtf8_ThrowsEncoding()
    {
        byte[] bad = [0x22, 0xFF, 0x22]; // " + invalid + "
        JsoncheckException ex = Assert.Throws<JsoncheckException>(() => JsonChecker.Check(bad, "bad.json"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void ErrorLine_ReturnsTheOffendingLine()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("{\"a\":1,}");
        CheckResult r = JsonChecker.Check(utf8, "in");
        Assert.False(r.Valid);
        Assert.True(r.Line >= 1);
        string line = JsonChecker.ErrorLine(utf8, r.Line!.Value);
        Assert.Contains("\"a\"", line);
    }
}
