using Gitwhy;

namespace Gitwhy.Tests;

/// <summary>核心纯函数：blame porcelain 解析与 --line 行号校验（与 I/O 分离）。</summary>
public class GitBlameParserTests
{
    private const string Sample = """
        aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa 1 1 1
        author Alice
        author-mail <a@x>
        author-time 0
        author-tz +0800
        committer Alice
        committer-mail <a@x>
        committer-time 0
        committer-tz +0800
        summary init blame
        filename README.md
        	hello
        """;

    [Fact]
    public void Parse_Empty_ReturnsNull()
    {
        Assert.Null(GitBlameParser.Parse(""));
        Assert.Null(GitBlameParser.Parse("   "));
    }

    [Fact]
    public void Parse_SwallowsCrlf_AndFormatsAuthorDate()
    {
        string porcelain = Sample.Replace("\n", "\r\n", StringComparison.Ordinal);
        ParsedChange? parsed = GitBlameParser.Parse(porcelain);
        Assert.NotNull(parsed);
        Assert.Equal("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", parsed.Sha);
        Assert.Equal("Alice", parsed.AuthorName);
        Assert.Equal("a@x", parsed.AuthorEmail);
        Assert.Equal("init blame", parsed.Subject);
        Assert.DoesNotContain("hello", parsed.Subject);
        Assert.DoesNotContain("hello", parsed.AuthorName);
        Assert.DoesNotContain("hello", parsed.Sha);
        Assert.Null(parsed.Insertions);
        Assert.Null(parsed.Deletions);
        Assert.Equal("1970-01-01T08:00:00+08:00", parsed.AuthorDate);
    }

    [Fact]
    public void IsUncommitted_AllZeroSha()
    {
        Assert.True(GitBlameParser.IsUncommitted("0000000000000000000000000000000000000000"));
        Assert.False(GitBlameParser.IsUncommitted("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("99", 99)]
    public void TryParseLineNumber_AcceptsPositive(string raw, int expected)
    {
        Assert.True(GitBlameParser.TryParseLineNumber(raw, out int line));
        Assert.Equal(expected, line);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("foo")]
    [InlineData("1.5")]
    [InlineData("+1")]
    public void TryParseLineNumber_RejectsIllegal(string? raw)
        => Assert.False(GitBlameParser.TryParseLineNumber(raw, out _));

    [Fact]
    public void StripMail_RemovesBrackets()
        => Assert.Equal("a@x", GitBlameParser.StripMail("<a@x>"));
}
