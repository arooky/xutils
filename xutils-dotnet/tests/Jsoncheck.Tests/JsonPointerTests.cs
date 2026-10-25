using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>RFC 6901 解析与求值（设计文档 §2.2 --get）。</summary>
public class JsonPointerTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("/", new[] { "" })]
    [InlineData("/a", new[] { "a" })]
    [InlineData("/a/b", new[] { "a", "b" })]
    [InlineData("/a~1b", new[] { "a/b" })]
    [InlineData("/c~0d", new[] { "c~d" })]
    [InlineData("/~0~1", new[] { "~/" })]
    public void Parse_ValidTokens(string pointer, string[] expected)
    {
        Assert.True(JsonPointer.TryParse(pointer, out string[] tokens, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, tokens);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a/b")]
    [InlineData("/a~")]
    [InlineData("/a~2")]
    [InlineData("/~")]
    public void Parse_InvalidSyntax(string pointer)
    {
        Assert.False(JsonPointer.TryParse(pointer, out string[] tokens, out string? error));
        Assert.NotNull(error);
        Assert.Empty(tokens);
        Assert.Contains("JSON Pointer", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_NestedNumber()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":{"b":1}}""");
        Assert.Equal(PointerEvaluation.Found, Eval(doc.RootElement, "/a/b", out JsonElement value, out string? member));
        Assert.Null(member);
        Assert.Equal(1, value.GetInt32());
    }

    [Fact]
    public void Evaluate_MissingIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":{"b":1}}""");
        Assert.Equal(PointerEvaluation.Missing, Eval(doc.RootElement, "/a/x", out _, out _));
    }

    [Fact]
    public void Evaluate_ArrayLeadingZeroIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("[10,20]");
        Assert.Equal(PointerEvaluation.Missing, Eval(doc.RootElement, "/01", out _, out _));
    }

    [Fact]
    public void Evaluate_ArrayDashIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("[10]");
        Assert.Equal(PointerEvaluation.Missing, Eval(doc.RootElement, "/-", out _, out _));
    }

    [Fact]
    public void Evaluate_EmptyKeyAndScalarDrillAndHugeIndex()
    {
        using JsonDocument obj = JsonDocument.Parse("""{"":1}""");
        Assert.Equal(PointerEvaluation.Found, Eval(obj.RootElement, "/", out JsonElement value, out _));
        Assert.Equal(1, value.GetInt32());

        using JsonDocument scalar = JsonDocument.Parse("1");
        Assert.Equal(PointerEvaluation.Missing, Eval(scalar.RootElement, "/a", out _, out _));

        using JsonDocument array = JsonDocument.Parse("[1]");
        Assert.Equal(PointerEvaluation.Missing, Eval(array.RootElement, "/999999999999", out _, out _));
    }

    [Fact]
    public void Evaluate_DuplicateMember_IsAmbiguousAndDropsValues()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":1,"a":2,"a":3}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(doc.RootElement, "/a", out JsonElement value, out string? member));
        Assert.Equal("a", member);
        Assert.Equal(default, value);
    }

    [Fact]
    public void Evaluate_IntermediateDuplicate_StopsBeforeChild()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":{"b":1},"a":{"b":2}}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(doc.RootElement, "/a/b", out _, out string? member));
        Assert.Equal("a", member);
    }

    [Fact]
    public void Evaluate_NestedDuplicate_NamesTheChild()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":{"b":1,"b":2}}""");
        Assert.Equal(PointerEvaluation.Found, Eval(doc.RootElement, "/a", out JsonElement parent, out _));
        Assert.Equal(JsonValueKind.Object, parent.ValueKind);
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(doc.RootElement, "/a/b", out _, out string? member));
        Assert.Equal("b", member);
    }

    [Fact]
    public void Evaluate_UnrelatedDuplicate_StillFindsUniqueMember()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"ok":1,"a":1,"a":2}""");
        Assert.Equal(PointerEvaluation.Found, Eval(doc.RootElement, "/ok", out JsonElement value, out string? member));
        Assert.Null(member);
        Assert.Equal(1, value.GetInt32());
        Assert.Equal(PointerEvaluation.Missing, Eval(doc.RootElement, "/missing", out _, out _));
    }

    [Fact]
    public void Evaluate_EmptyPointer_IgnoresInternalDuplicates()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":1,"a":2}""");
        Assert.True(JsonPointer.TryParse("", out string[] tokens, out _));
        Assert.Empty(tokens);
        Assert.Equal(PointerEvaluation.Found, JsonPointer.Evaluate(doc.RootElement, tokens, out JsonElement value, out string? member));
        Assert.Null(member);
        Assert.Equal(JsonValueKind.Object, value.ValueKind);
        Assert.Equal(2, value.EnumerateObject().Count());
    }

    [Fact]
    public void Evaluate_UnicodeEscape_SameDecodedNameIsAmbiguous()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":1,"\u0061":2}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(doc.RootElement, "/a", out _, out string? member));
        Assert.Equal("a", member);

        using JsonDocument accent = JsonDocument.Parse("""{"\u00e9":1,"é":2}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(accent.RootElement, "/é", out _, out string? accentMember));
        Assert.Equal("é", accentMember);
    }

    [Fact]
    public void Evaluate_PointerEscape_MatchesDecodedNameOnly()
    {
        using JsonDocument dup = JsonDocument.Parse("""{"a/b":1,"a/b":2}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(dup.RootElement, "/a~1b", out _, out string? member));
        Assert.Equal("a/b", member);

        using JsonDocument distinct = JsonDocument.Parse("""{"a/b":1,"a~1b":2}""");
        Assert.Equal(PointerEvaluation.Found, Eval(distinct.RootElement, "/a~1b", out JsonElement slash, out _));
        Assert.Equal(1, slash.GetInt32());
        Assert.Equal(PointerEvaluation.Found, Eval(distinct.RootElement, "/a~01b", out JsonElement literal, out _));
        Assert.Equal(2, literal.GetInt32());
    }

    [Fact]
    public void Evaluate_EmptyKeyDuplicate_AndJsonNull_AndArraySibling()
    {
        using JsonDocument empty = JsonDocument.Parse("""{"":1,"":2}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(empty.RootElement, "/", out _, out string? member));
        Assert.Equal("", member);

        using JsonDocument nil = JsonDocument.Parse("""{"a":null}""");
        Assert.Equal(PointerEvaluation.Found, Eval(nil.RootElement, "/a", out JsonElement value, out _));
        Assert.Equal(JsonValueKind.Null, value.ValueKind);

        using JsonDocument both = JsonDocument.Parse("""{"a":null,"a":1}""");
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(both.RootElement, "/a", out _, out _));

        using JsonDocument array = JsonDocument.Parse("""[{"a":1,"a":2},7]""");
        Assert.Equal(PointerEvaluation.Found, Eval(array.RootElement, "/1", out JsonElement sibling, out _));
        Assert.Equal(7, sibling.GetInt32());
        Assert.Equal(PointerEvaluation.Ambiguous, Eval(array.RootElement, "/0/a", out _, out string? child));
        Assert.Equal("a", child);
    }

    private static PointerEvaluation Eval(JsonElement root, string pointer, out JsonElement value, out string? member)
    {
        Assert.True(JsonPointer.TryParse(pointer, out string[] tokens, out string? error));
        Assert.Null(error);
        return JsonPointer.Evaluate(root, tokens, out value, out member);
    }
}
