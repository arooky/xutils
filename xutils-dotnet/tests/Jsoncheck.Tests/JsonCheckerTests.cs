using System.Text;
using System.Text.Json;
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

    [Fact]
    public void Pretty_PreservesDuplicateKeys()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1,"a":2}"""), "in", pretty: true);
        Assert.True(r.Valid);
        Assert.Equal(1, r.PropertyCount);
        Assert.Equal("{\n  \"a\": 1,\n  \"a\": 2\n}\n", r.Pretty);
    }

    [Fact]
    public void Pretty_UsesTwoSpaceIndentAndTrailingLf()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"name":"xutils","ok":true}"""), "in", pretty: true);
        Assert.True(r.Valid);
        Assert.Equal("{\n  \"name\": \"xutils\",\n  \"ok\": true\n}\n", r.Pretty);
    }

    [Fact]
    public void Pretty_KeepsChineseUnescaped()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"中文":"值"}"""), "in", pretty: true);
        Assert.True(r.Valid);
        Assert.Contains("中文", r.Pretty);
        Assert.DoesNotContain("\\u", r.Pretty);
    }

    [Fact]
    public void DuplicateKeys_Off_DoesNotReport()
    {
        CheckResult r = Check("""{"a":1,"a":2}""");
        Assert.True(r.Valid);
        Assert.Null(r.Duplicates);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void DuplicateKeys_On_ReportsSecondKey()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1,"a":2}"""), "in", duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Single(r.Duplicates);
        DuplicateHit hit = r.Duplicates[0];
        Assert.Equal("/a", hit.Pointer);
        Assert.Equal("a", hit.Key);
        Assert.Equal(2, hit.Occurrence);
        Assert.Equal(1, hit.Line);
        Assert.Equal(8, hit.Column);
        Assert.Equal("object", r.RootKind);
    }

    [Fact]
    public void DuplicateKeys_NestedAndArrayPointers()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"obj":{"x":1,"x":2},"arr":[{"k":1},{"k":1,"k":2}]}"""),
            "in",
            duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Equal(2, r.Duplicates.Length);
        Assert.Equal("/obj/x", r.Duplicates[0].Pointer);
        Assert.Equal("/arr/1/k", r.Duplicates[1].Pointer);
    }

    [Fact]
    public void DuplicateKeys_EscapesSlashAndTildeInPointer()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"a/b":1,"a/b":2,"c~d":1,"c~d":2}"""),
            "in",
            duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Equal("/a~1b", r.Duplicates[0].Pointer);
        Assert.Equal("/c~0d", r.Duplicates[1].Pointer);
    }

    [Fact]
    public void DuplicateKeys_TripleOccurrence_TwoHits()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1,"a":2,"a":3}"""), "in", duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Equal(2, r.Duplicates.Length);
        Assert.Equal(2, r.Duplicates[0].Occurrence);
        Assert.Equal(3, r.Duplicates[1].Occurrence);
    }

    [Fact]
    public void DuplicateKeys_None_EmptyArray()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1}"""), "in", duplicateKeys: true);
        Assert.True(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Empty(r.Duplicates);
    }

    [Fact]
    public void Get_NestedNumber_ClonesElement()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":{"b":1}}"""), "in", jsonPointer: "/a/b");
        Assert.True(r.Valid);
        Assert.NotNull(r.Get);
        Assert.Equal(JsonValueKind.Number, r.Get.Value.ValueKind);
        Assert.Equal(1, r.Get.Value.GetInt32());
        Assert.Equal("1\n", JsonChecker.FormatCompact(r.Get.Value));
    }

    [Fact]
    public void Get_NotFound_SetsErrorCode()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":{"b":1}}"""), "in", jsonPointer: "/a/x");
        Assert.False(r.Valid);
        Assert.Equal("not_found", r.ErrorCode);
        Assert.Null(r.Get);
        Assert.Equal("object", r.RootKind);
    }

    [Fact]
    public void Get_InvalidPointer_ThrowsAfterValidJson()
    {
        JsoncheckException ex = Assert.Throws<JsoncheckException>(
            () => JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1}"""), "in", jsonPointer: "a/b"));
        Assert.Equal("invalid_pointer", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void Get_InvalidJson_DoesNotThrowPointer()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1,}"""), "in", jsonPointer: "not-a-pointer");
        Assert.False(r.Valid);
        Assert.Null(r.ErrorCode);
        Assert.Null(r.Get);
    }
}
