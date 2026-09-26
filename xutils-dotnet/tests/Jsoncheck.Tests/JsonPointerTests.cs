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
        Assert.True(JsonPointer.TryParse("/a/b", out string[] tokens, out _));
        Assert.True(JsonPointer.TryEvaluate(doc.RootElement, tokens, out JsonElement value));
        Assert.Equal(1, value.GetInt32());
    }

    [Fact]
    public void Evaluate_MissingIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("""{"a":{"b":1}}""");
        Assert.True(JsonPointer.TryParse("/a/x", out string[] tokens, out _));
        Assert.False(JsonPointer.TryEvaluate(doc.RootElement, tokens, out _));
    }

    [Fact]
    public void Evaluate_ArrayLeadingZeroIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("[10,20]");
        Assert.True(JsonPointer.TryParse("/01", out string[] tokens, out _));
        Assert.False(JsonPointer.TryEvaluate(doc.RootElement, tokens, out _));
    }

    [Fact]
    public void Evaluate_ArrayDashIsNotFound()
    {
        using JsonDocument doc = JsonDocument.Parse("[10]");
        Assert.True(JsonPointer.TryParse("/-", out string[] tokens, out _));
        Assert.False(JsonPointer.TryEvaluate(doc.RootElement, tokens, out _));
    }

    [Fact]
    public void Evaluate_EmptyKeyAndScalarDrillAndHugeIndex()
    {
        using JsonDocument obj = JsonDocument.Parse("""{"":1}""");
        Assert.True(JsonPointer.TryParse("/", out string[] empty, out _));
        Assert.True(JsonPointer.TryEvaluate(obj.RootElement, empty, out JsonElement value));
        Assert.Equal(1, value.GetInt32());

        using JsonDocument scalar = JsonDocument.Parse("1");
        Assert.True(JsonPointer.TryParse("/a", out string[] drill, out _));
        Assert.False(JsonPointer.TryEvaluate(scalar.RootElement, drill, out _));

        using JsonDocument array = JsonDocument.Parse("[1]");
        Assert.True(JsonPointer.TryParse("/999999999999", out string[] huge, out _));
        Assert.False(JsonPointer.TryEvaluate(array.RootElement, huge, out _));
    }
}
