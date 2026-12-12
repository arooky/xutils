using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>--expect-type 纯函数：同一次解析上的根类型断言，不触碰文件。</summary>
public class JsonCheckerExpectTypeTests
{
    private static CheckResult Check(string json, string? expectedType, string? pointer = null, bool pretty = false, bool duplicateKeys = false)
        => JsonChecker.Check(Encoding.UTF8.GetBytes(json), "in", pretty, duplicateKeys, pointer, expectedType);

    [Theory]
    [InlineData("{}", "object", 0, null)]
    [InlineData("[]", "array", null, 0)]
    [InlineData("\"hi\"", "string", null, null)]
    [InlineData("0", "number", null, null)]
    [InlineData("true", "boolean", null, null)]
    [InlineData("false", "boolean", null, null)]
    [InlineData("null", "null", null, null)]
    public void SixRootTypes_Match(string json, string expected, int? properties, int? elements)
    {
        CheckResult r = Check(json, expected);
        Assert.True(r.Valid);
        Assert.Equal(expected, r.RootKind);
        Assert.Equal(expected, r.ExpectedType);
        Assert.Equal(properties, r.PropertyCount);
        Assert.Equal(elements, r.ElementCount);
        Assert.Null(r.Line);
        Assert.Null(r.Column);
        Assert.Null(r.ErrorCode);
    }

    [Fact]
    public void StringNull_IsNotJsonNull()
    {
        CheckResult asNull = Check("\"null\"", "null");
        Assert.False(asNull.Valid);
        Assert.Equal("string", asNull.RootKind);
        Assert.Equal("null", asNull.ExpectedType);
        Assert.Equal("type_mismatch", asNull.ErrorCode);
        Assert.Equal("expected root type 'null', found 'string'", asNull.Message);
        Assert.Null(asNull.Line);
        Assert.Null(asNull.Column);

        CheckResult asString = Check("\"null\"", "string");
        Assert.True(asString.Valid);
        Assert.Equal("string", asString.RootKind);
        Assert.Equal("string", asString.ExpectedType);
    }

    [Fact]
    public void JsonNull_MatchesOnlyNull()
    {
        CheckResult match = Check("null", "null");
        Assert.True(match.Valid);
        Assert.Equal("null", match.RootKind);
        Assert.Equal("null", match.ExpectedType);

        CheckResult mismatch = Check("null", "string");
        Assert.False(mismatch.Valid);
        Assert.Equal("null", mismatch.RootKind);
        Assert.Equal("string", mismatch.ExpectedType);
        Assert.Equal("type_mismatch", mismatch.ErrorCode);
    }

    [Fact]
    public void Mismatch_KeepsStructureAndPretty_DoesNotGet()
    {
        CheckResult r = Check("""{"a":1}""", "array", pointer: "not-a-pointer", pretty: true, duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(1, r.PropertyCount);
        Assert.Null(r.ElementCount);
        Assert.Equal(2, r.Depth);
        Assert.Equal(7, r.Bytes);
        Assert.Equal("array", r.ExpectedType);
        Assert.Equal("type_mismatch", r.ErrorCode);
        Assert.Null(r.Line);
        Assert.Null(r.Column);
        Assert.Null(r.Get);
        Assert.NotNull(r.Duplicates);
        Assert.Empty(r.Duplicates);
        Assert.Equal("{\n  \"a\": 1\n}\n", r.Pretty);
    }

    [Fact]
    public void SyntaxFailure_WinsOverTypeAndPointer()
    {
        CheckResult r = Check("{", "array", pointer: "not-a-pointer");
        Assert.False(r.Valid);
        Assert.Null(r.RootKind);
        Assert.Null(r.ErrorCode);
        Assert.Equal("array", r.ExpectedType);
        Assert.NotNull(r.Line);
        Assert.NotNull(r.Column);
        Assert.Null(r.Get);
    }

    [Fact]
    public void DuplicateKeys_WinOverTypeMismatch()
    {
        CheckResult r = Check("""{"a":1,"a":2}""", "array", pointer: "/a", duplicateKeys: true, pretty: true);
        Assert.False(r.Valid);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(1, r.PropertyCount);
        Assert.Equal("array", r.ExpectedType);
        Assert.Null(r.ErrorCode);
        Assert.Null(r.Get);
        Assert.NotNull(r.Duplicates);
        Assert.NotEmpty(r.Duplicates);
        Assert.NotNull(r.Line);
        Assert.Contains("duplicate object key", r.Message);
        Assert.NotNull(r.Pretty);
    }

    [Fact]
    public void TypeMatch_ThenPointerNotFound_KeepsExpectedType()
    {
        CheckResult r = Check("{}", "object", pointer: "/missing");
        Assert.False(r.Valid);
        Assert.Equal("not_found", r.ErrorCode);
        Assert.Equal("object", r.RootKind);
        Assert.Equal("object", r.ExpectedType);
        Assert.Null(r.Get);
        Assert.Null(r.Line);
    }

    [Fact]
    public void TypeMatch_ThenInvalidPointer_Throws()
    {
        JsoncheckException ex = Assert.Throws<JsoncheckException>(
            () => Check("{}", "object", pointer: "not-a-pointer"));
        Assert.Equal("invalid_pointer", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void TypeMatch_ThenGet_UsesSameDocument()
    {
        CheckResult r = Check("""{"a":{"b":1}}""", "object", pointer: "/a/b");
        Assert.True(r.Valid);
        Assert.Equal("object", r.ExpectedType);
        Assert.Equal(3, r.Depth);
        Assert.Equal(1, r.Get!.Value.GetInt32());
    }

    [Fact]
    public void Bom_StrippedBeforeTypeAssertion()
    {
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"a\":1}")];
        CheckResult match = JsonChecker.Check(withBom, "bom.json", expectedType: "object");
        Assert.True(match.Valid);
        Assert.Equal(7, match.Bytes);
        Assert.Equal("object", match.ExpectedType);

        CheckResult mismatch = JsonChecker.Check(withBom, "bom.json", expectedType: "array");
        Assert.False(mismatch.Valid);
        Assert.Equal(7, mismatch.Bytes);
        Assert.Equal("object", mismatch.RootKind);
        Assert.Equal("type_mismatch", mismatch.ErrorCode);
        Assert.Null(mismatch.Line);
    }

    [Fact]
    public void InvalidUtf8_ThrowsBeforeTypeAssertion()
    {
        JsoncheckException ex = Assert.Throws<JsoncheckException>(
            () => JsonChecker.Check((byte[])[0xFF], "bad.json", expectedType: "object"));
        Assert.Equal("invalid_encoding", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void HumanLine_TypeMismatch_OmitsEmptyLineAndColumn()
    {
        CheckResult r = Check("""{"a":1}""", "array");
        string line = r.ToHumanLine(color: false);
        Assert.Equal("invalid  in  expected root type 'array', found 'object'\n", line);
        Assert.DoesNotContain("line=", line);
        Assert.DoesNotContain("column=", line);
    }

    [Fact]
    public void Envelope_TypeMismatch_AndOmittedWhenUnset()
    {
        CheckResult mismatch = Check("""{"a":1}""", "number");
        using JsonDocument failed = JsonDocument.Parse(JsonOut.Envelope(mismatch));
        JsonElement result = failed.RootElement.GetProperty("result");
        Assert.False(failed.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("type_mismatch", failed.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("number", result.GetProperty("expected_type").GetString());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(1, result.GetProperty("property_count").GetInt32());
        Assert.Equal(2, result.GetProperty("depth").GetInt32());
        Assert.Equal(7, result.GetProperty("bytes").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        Assert.False(result.TryGetProperty("get", out _));

        CheckResult plain = JsonChecker.Check(Encoding.UTF8.GetBytes("{}"), "in");
        Assert.DoesNotContain("expected_type", JsonOut.Envelope(plain));
    }
}
