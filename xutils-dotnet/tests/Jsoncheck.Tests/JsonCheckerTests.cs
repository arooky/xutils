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
        Assert.Null(r.ExpectedType);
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
        var excerpt = new ErrorExcerpt();
        excerpt.Observe(utf8, r.Line - 1, r.Column - 1);
        string line = excerpt.Format(r.Line!.Value, r.Column!.Value);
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

    [Theory]
    [InlineData("{\"a\":1,}", 1, 8, 8)]
    [InlineData("{\"中\":1,}", 1, 10, 10)]
    [InlineData("\"\\q\"", 1, 3, 4)]
    [InlineData("\"\\u12\"", 1, 6, 6)]
    [InlineData("\"a\nb\"", 1, 3, 5)]
    [InlineData("+1", 1, 1, 2)]
    [InlineData("01", 1, 2, 2)]
    [InlineData("{\"a\":1}//x", 1, 8, 10)]
    [InlineData("#", 1, 1, 1)]
    [InlineData("[1,]", 1, 4, 4)]
    [InlineData("{\"a\":", 1, 6, 5)]
    [InlineData("{\"a\":1}\n{\"b\":2}", 2, 1, 15)]
    [InlineData("   \n  ", 2, 3, 6)]
    [InlineData("{\r\"a\":1,}", 1, 9, 9)]
    public void InvalidJson_LineColumnAndBytes_DoNotDependOnExceptionText(string json, int line, int column, int bytes)
    {
        CheckResult r = Check(json);
        Assert.False(r.Valid);
        Assert.Equal(line, r.Line);
        Assert.Equal(column, r.Column);
        Assert.Equal(bytes, r.Bytes);
        Assert.False(string.IsNullOrWhiteSpace(r.Message));
        Assert.Null(r.RootKind);
        Assert.Null(r.Get);
    }

    [Fact]
    public void WhitespaceOnly_IsInvalidNotEncodingError()
    {
        CheckResult r = Check(" \t\r ");
        Assert.False(r.Valid);
        Assert.Equal(4, r.Bytes);
        Assert.Null(r.ErrorCode);
    }

    [Fact]
    public void BomOnly_IsEmptyDocument()
    {
        CheckResult r = JsonChecker.Check((byte[])[0xEF, 0xBB, 0xBF], "bom.json");
        Assert.False(r.Valid);
        Assert.Equal(0, r.Bytes);
        Assert.Equal(1, r.Line);
        Assert.Equal(1, r.Column);
    }

    [Fact]
    public void LoneCr_IsWhitespaceAndSameLine()
    {
        CheckResult r = Check("{\r\"a\": 1\r}");
        Assert.True(r.Valid);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void TopLevelScalars_AreValid()
    {
        Assert.Equal("boolean", Check("false").RootKind);
        Assert.Equal("string", Check("\"\"").RootKind);
        Assert.Equal("number", Check("-0").RootKind);
        Assert.Equal("number", Check("1e2").RootKind);
        Assert.True(Check("\"\\uD83D\\uDE00\"").Valid);
        Assert.True(Check("{\"a\":\"😀\"}").Valid);
    }

    [Fact]
    public void InvalidUtf8Sequences_ThrowEncoding()
    {
        byte[][] samples = [[0xC0, 0x80], [0xE4], [0xED, 0xA0, 0x80]];
        foreach (byte[] bad in samples)
        {
            JsoncheckException ex = Assert.Throws<JsoncheckException>(() => JsonChecker.Check(bad, "bad.json"));
            Assert.Equal("invalid_encoding", ex.Code);
            Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        }
    }

    [Fact]
    public void Depth64_IsValid_Depth65_IsInvalidJson()
    {
        string ok = new string('[', 64) + new string(']', 64);
        CheckResult valid = Check(ok);
        Assert.True(valid.Valid);
        Assert.Equal(64, valid.Depth);
        Assert.Equal("array", valid.RootKind);

        string tooDeep = new string('[', 65) + new string(']', 65);
        CheckResult invalid = Check(tooDeep);
        Assert.False(invalid.Valid);
        Assert.Null(invalid.Depth);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Message));
    }

    [Fact]
    public void LongString_IsValidAndByteCountMatches()
    {
        string body = new string('a', 64 * 1024);
        CheckResult r = Check("\"" + body + "\"");
        Assert.True(r.Valid);
        Assert.Equal("string", r.RootKind);
        Assert.Equal(body.Length + 2, r.Bytes);
        Assert.Equal(1, r.Depth);
    }

    [Fact]
    public void TruncatedLargeArray_IsInvalidWithoutThrowing()
    {
        CheckResult r = Check(new string('[', 8192));
        Assert.False(r.Valid);
        Assert.Equal(8192, r.Bytes);
        Assert.True(r.Line >= 1);
        Assert.True(r.Column >= 1);
    }

    [Fact]
    public void DuplicateKeys_Crlf_UsesLfLineBreaks()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("{\r\n\"a\":1,\r\n\"a\":2}"), "in", duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Equal(3, r.Duplicates[0].Line);
        Assert.Equal(1, r.Duplicates[0].Column);
        Assert.Equal("/a", r.Duplicates[0].Pointer);
    }

    [Fact]
    public void DuplicateKeys_StringPayload_IsNotAKey()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"a":"\"a\":1,\"a\":2"}"""),
            "in",
            duplicateKeys: true);
        Assert.True(r.Valid);
        Assert.Empty(r.Duplicates!);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void DuplicateKeys_ManyHits_AreCountedInOrder()
    {
        var sb = new StringBuilder();
        sb.Append('{');
        for (int i = 0; i < 40; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("\"k\":");
            sb.Append(i);
        }
        sb.Append('}');
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes(sb.ToString()), "in", duplicateKeys: true);
        Assert.False(r.Valid);
        Assert.NotNull(r.Duplicates);
        Assert.Equal(39, r.Duplicates.Length);
        Assert.Equal(2, r.Duplicates[0].Occurrence);
        Assert.Equal(40, r.Duplicates[^1].Occurrence);
        Assert.Equal(1, r.PropertyCount);
    }

    [Fact]
    public void Get_DuplicateMember_IsAmbiguousPointer()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("""{"a":1,"a":2}""");
        CheckResult r = JsonChecker.Check(utf8, "dup.json", jsonPointer: "/a", expectedType: "object");
        Assert.False(r.Valid);
        Assert.Equal("ambiguous_pointer", r.ErrorCode);
        Assert.Equal("JSON Pointer '/a' is ambiguous; object member 'a' is not unique", r.Message);
        Assert.Equal("dup.json", r.Source);
        Assert.Equal("object", r.RootKind);
        Assert.Equal(1, r.PropertyCount);
        Assert.Null(r.ElementCount);
        Assert.Equal(2, r.Depth);
        Assert.Equal(utf8.Length, r.Bytes);
        Assert.Equal("object", r.ExpectedType);
        Assert.Null(r.Line);
        Assert.Null(r.Column);
        Assert.Null(r.Get);
        Assert.Null(r.Duplicates);

        string human = r.ToHumanBlock(color: false);
        Assert.Contains("invalid", human);
        Assert.Contains("not unique", human);
        Assert.DoesNotContain("line", human);
        Assert.Equal("invalid", r.ToQuietLine());
        using JsonDocument env = JsonDocument.Parse(JsonOut.Envelope(r));
        JsonElement result = env.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        Assert.False(result.TryGetProperty("get", out _));
        Assert.Equal("ambiguous_pointer", env.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("object", result.GetProperty("expected_type").GetString());
    }

    [Fact]
    public void Get_DuplicateMember_PriorityAndUnrelatedAndEmptyPointer()
    {
        byte[] dup = Encoding.UTF8.GetBytes("""{"a":1,"a":2}""");

        CheckResult syntax = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"a":1,"a":2,}"""), "in", jsonPointer: "/a");
        Assert.Null(syntax.ErrorCode);
        Assert.Null(syntax.Get);
        Assert.NotNull(syntax.Line);

        CheckResult flagged = JsonChecker.Check(dup, "in", duplicateKeys: true, jsonPointer: "/a");
        Assert.Null(flagged.ErrorCode);
        Assert.Contains("duplicate object key", flagged.Message);
        Assert.Null(flagged.Get);

        CheckResult type = JsonChecker.Check(dup, "in", jsonPointer: "/a", expectedType: "array");
        Assert.Equal("type_mismatch", type.ErrorCode);
        Assert.Null(type.Get);
        Assert.DoesNotContain("ambiguous", type.Message);

        JsoncheckException pointer = Assert.Throws<JsoncheckException>(
            () => JsonChecker.Check(dup, "in", jsonPointer: "not-a-pointer"));
        Assert.Equal("invalid_pointer", pointer.Code);

        CheckResult missing = JsonChecker.Check(dup, "in", jsonPointer: "/b");
        Assert.Equal("not_found", missing.ErrorCode);
        Assert.Null(missing.Get);

        CheckResult unrelated = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"ok":4,"a":1,"a":2}"""),
            "in",
            jsonPointer: "/ok");
        Assert.True(unrelated.Valid);
        Assert.Equal(4, unrelated.Get!.Value.GetInt32());

        CheckResult whole = JsonChecker.Check(dup, "in", jsonPointer: "");
        Assert.True(whole.Valid);
        Assert.Null(whole.ErrorCode);
        Assert.Equal(JsonValueKind.Object, whole.Get!.Value.ValueKind);
        Assert.Equal(2, whole.Get.Value.EnumerateObject().Count());

        CheckResult nested = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"a":{"b":1},"a":{"b":2}}"""),
            "in",
            jsonPointer: "/a/b");
        Assert.Equal("ambiguous_pointer", nested.ErrorCode);
        Assert.Contains("member 'a' is not unique", nested.Message);
        Assert.Null(nested.Get);

        CheckResult escaped = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"a":1,"\u0061":2}"""),
            "in",
            jsonPointer: "/a");
        Assert.Equal("ambiguous_pointer", escaped.ErrorCode);
        Assert.Null(escaped.Get);
    }

    [Fact]
    public void Get_DuplicateKeysFlag_DoesNotGet()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"a":1,"a":2}"""),
            "in",
            duplicateKeys: true,
            jsonPointer: "/a");
        Assert.False(r.Valid);
        Assert.Null(r.Get);
        Assert.NotNull(r.Duplicates);
        Assert.Equal("duplicate object key 'a'", r.Message);
    }

    [Fact]
    public void HumanLine_EscapesNewlinesSoEachFileStaysOneLine()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("{\"a\\nb\":1,\"a\\nb\":2}"),
            "dup.json",
            duplicateKeys: true);
        string line = r.ToHumanLine(color: false);
        Assert.False(line.Contains('\n') && line.TrimEnd('\n').Contains('\n'));
        Assert.StartsWith("invalid  dup.json  line=", line);
        Assert.EndsWith("\n", line);
        Assert.Contains("duplicate object key 'a\\nb'", line);
        Assert.Contains("\n", r.Message);
    }
}
