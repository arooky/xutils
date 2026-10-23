using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>--pretty --sort-keys 纯函数：解码后键名 Ordinal 稳定排序，数组不重排，重复键全保留。</summary>
public class JsonCheckerSortKeysTests
{
    private static string Sorted(string json)
        => JsonChecker.Check(Encoding.UTF8.GetBytes(json), "in", pretty: true, sortKeys: true).Pretty!;

    private static string Plain(string json)
        => JsonChecker.Check(Encoding.UTF8.GetBytes(json), "in", pretty: true).Pretty!;

    [Fact]
    public void NestedObjects_SortedRecursively()
    {
        string r = Sorted("""{"b":{"d":1,"c":2},"a":{"z":{"y":1,"x":2}}}""");
        Assert.Equal(
            "{\n  \"a\": {\n    \"z\": {\n      \"x\": 2,\n      \"y\": 1\n    }\n  },\n  \"b\": {\n    \"c\": 2,\n    \"d\": 1\n  }\n}\n",
            r);
    }

    [Fact]
    public void Arrays_KeepOrder_ButObjectsInsideAreSorted()
    {
        string r = Sorted("""[3,1,{"b":1,"a":[{"d":0,"c":0},2,1]},"x"]""");
        Assert.Equal(
            "[\n  3,\n  1,\n  {\n    \"a\": [\n      {\n        \"c\": 0,\n        \"d\": 0\n      },\n      2,\n      1\n    ],\n    \"b\": 1\n  },\n  \"x\"\n]\n",
            r);
    }

    [Fact]
    public void DuplicateKeys_StableAndAllKept()
    {
        string r = Sorted("""{"b":1,"a":"first","b":2,"a":"second","a":"third"}""");
        Assert.Equal(
            "{\n  \"a\": \"first\",\n  \"a\": \"second\",\n  \"a\": \"third\",\n  \"b\": 1,\n  \"b\": 2\n}\n",
            r);
    }

    [Fact]
    public void Ordinal_NotCulture_UppercaseAndUnderscoreBeforeLowercase()
    {
        string r = Sorted("""{"a":1,"_":2,"B":3,"A":4,"10":5,"9":6}""");
        Assert.Equal("{\n  \"10\": 5,\n  \"9\": 6,\n  \"A\": 4,\n  \"B\": 3,\n  \"_\": 2,\n  \"a\": 1\n}\n", r);
    }

    [Fact]
    public void EscapedKeys_ComparedByDecodedName()
    {
        // \u0062 解码为 b，应排在 a 之后；\u00e9 与字面量 é 是同名重复键，保持原顺序。
        string r = Sorted("{\"\\u0062\":1,\"a\":2,\"\\u00e9\":\"esc\",\"é\":\"lit\"}");
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1,\n  \"é\": \"esc\",\n  \"é\": \"lit\"\n}\n", r);
    }

    [Fact]
    public void Unicode_OrdinalIsUtf16CodeUnitOrder()
    {
        // UTF-16 序：é(00E9) < 中(4E2D) < 😀(D83D…) < ！(FF01)；按码点则 ！ 会排在 😀 之前。
        string r = Sorted("""{"！":1,"😀":2,"中":3,"é":4,"z":5}""");
        Assert.Equal("{\n  \"z\": 5,\n  \"é\": 4,\n  \"中\": 3,\n  \"\\uD83D\\uDE00\": 2,\n  \"！\": 1\n}\n", r);
    }

    [Fact]
    public void EscapedAndControlKeys_SameEncodingAsPlainPretty()
    {
        // 已按序的输入：排序输出必须与 --pretty 字节一致（名称转义规则不另起一套）。
        string json = "{\"\\u0001\":1,\"<\":2,\"a\\\"b\":3,\"b\\\\c\":4,\"é\":5,\"\\u2028x\":6,\"\\ud83d\\ude00\":7}";
        Assert.Equal(Plain(json), Sorted(json));
    }

    [Theory]
    [InlineData("\"hi\"")]
    [InlineData("1.50")]
    [InlineData("-0")]
    [InlineData("1e3")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("\"\\u4e2d\\n\"")]
    public void Scalars_AndEmptyContainers_SameAsPlainPretty(string json)
    {
        Assert.Equal(Plain(json), Sorted(json));
    }

    [Fact]
    public void Idempotent()
    {
        string once = Sorted("""{"b":[{"y":1,"x":{"q":1,"p":2}}],"a":1,"b":0,"中":"值"}""");
        Assert.Equal(once, Sorted(once));
    }

    [Fact]
    public void FormatsWithTwoSpacesLfAndTrailingNewline()
    {
        string r = Sorted("{\r\n\"b\" : 1 ,\r\n\"a\":2}");
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1\n}\n", r);
        Assert.DoesNotContain("\r", r);
    }

    [Fact]
    public void WithoutSortKeys_PrettyKeepsSourceOrder()
    {
        Assert.Equal("{\n  \"b\": 1,\n  \"a\": 2\n}\n", Plain("""{"b":1,"a":2}"""));
    }

    [Fact]
    public void FormatPretty_DefaultIsUnsorted()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"b":1,"a":2}""");
        Assert.Equal("{\n  \"b\": 1,\n  \"a\": 2\n}\n", JsonChecker.FormatPretty(doc.RootElement));
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1\n}\n", JsonChecker.FormatPretty(doc.RootElement, sortKeys: true));
    }

    [Fact]
    public void SortKeysWithoutPretty_ProducesNoPretty()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"b":1,"a":2}"""), "in", sortKeys: true);
        Assert.True(r.Valid);
        Assert.Null(r.Pretty);
    }

    [Fact]
    public void SyntaxFailure_NoPretty()
    {
        CheckResult r = JsonChecker.Check(Encoding.UTF8.GetBytes("""{"b":1,"a":}"""), "in", pretty: true, sortKeys: true);
        Assert.False(r.Valid);
        Assert.Null(r.Pretty);
        Assert.Null(r.ErrorCode);
        Assert.NotNull(r.Line);
    }

    [Fact]
    public void DuplicateFailure_BeforeType_KeepsSortedPretty()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"b":1,"a":2,"b":3}"""), "in",
            pretty: true, duplicateKeys: true, expectedType: "array", sortKeys: true);
        Assert.False(r.Valid);
        Assert.NotEmpty(r.Duplicates!);
        Assert.Null(r.ErrorCode);
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1,\n  \"b\": 3\n}\n", r.Pretty);
    }

    [Fact]
    public void TypeMismatch_KeepsSortedPretty()
    {
        CheckResult r = JsonChecker.Check(
            Encoding.UTF8.GetBytes("""{"b":1,"a":2}"""), "in",
            pretty: true, duplicateKeys: true, expectedType: "array", sortKeys: true);
        Assert.False(r.Valid);
        Assert.Equal("type_mismatch", r.ErrorCode);
        Assert.Empty(r.Duplicates!);
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1\n}\n", r.Pretty);
    }
}
