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
    public void IsUncommitted_AllZeroSha_NotHardcodedToForty()
    {
        Assert.True(GitBlameParser.IsUncommitted(new string('0', 40)));
        Assert.True(GitBlameParser.IsUncommitted(new string('0', 64)));
        Assert.False(GitBlameParser.IsUncommitted("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.False(GitBlameParser.IsUncommitted(new string('0', 39)));
        Assert.False(GitBlameParser.IsUncommitted(new string('0', 63) + "1"));
        Assert.Equal(64L * 1024 * 1024, GitProcess.MaxCombinedOutputBytes);
    }

    [Theory]
    [InlineData("1:1", 1, 1)]
    [InlineData("2:4", 2, 4)]
    [InlineData("1:10000", 1, 10000)]
    public void TryParseLineSpan_AcceptsClosedRange(string raw, int start, int end)
    {
        Assert.True(GitBlameParser.TryParseLineSpan(raw, out GitBlameParser.LineSpan span));
        Assert.Equal(start, span.Start);
        Assert.Equal(end, span.End);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1:")]
    [InlineData(":2")]
    [InlineData("0:1")]
    [InlineData("2:1")]
    [InlineData("1: 2")]
    [InlineData("+1:+2")]
    [InlineData("1:10001")]
    [InlineData("foo:bar")]
    public void TryParseLineSpan_RejectsIllegal(string? raw)
        => Assert.False(GitBlameParser.TryParseLineSpan(raw, out _));

    [Fact]
    public void ParseLines_KeepsPerLineMetadata_AndDropsSource()
    {
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO";
        string sha = new string('a', 40);
        string other = new string('b', 40);
        string porcelain = sha + " 2 2 1\n"
            + "author Alice\n"
            + "author-mail <a@x>\n"
            + "author-time 0\n"
            + "author-tz +0000\n"
            + "summary first\n"
            + "boundary\n"
            + "filename old.txt\n"
            + "\t" + secret + "\n"
            + other + " 1 1 1\n"
            + "author Bob\n"
            + "author-mail <b@x>\n"
            + "author-time 0\n"
            + "author-tz +0000\n"
            + "summary second\n"
            + "previous " + sha + " old name.txt\n"
            + "filename new name.txt\n"
            + "\tother\n";

        IReadOnlyList<BlameLineRecord> lines = GitBlameParser.ParseLines(porcelain);
        Assert.Equal(2, lines.Count);
        Assert.Equal(1, lines[0].Line);
        Assert.Equal("Bob", lines[0].AuthorName);
        Assert.Equal("second", lines[0].Subject);
        Assert.Equal("new name.txt", lines[0].OriginalPath);
        Assert.Equal(2, lines[1].Line);
        Assert.Equal("Alice", lines[1].AuthorName);
        Assert.Equal("first", lines[1].Subject);
        Assert.Equal("old.txt", lines[1].OriginalPath);
        Assert.Equal(sha, lines[1].Sha);
        Assert.NotEqual(lines[0].Sha, lines[1].Sha);
        foreach (BlameLineRecord line in lines)
        {
            Assert.DoesNotContain(secret, line.Subject);
            Assert.DoesNotContain(secret, line.AuthorName);
            Assert.DoesNotContain(secret, line.OriginalPath);
            Assert.DoesNotContain(secret, line.Sha);
        }
    }

    [Fact]
    public void ParseLines_SameSha_DoesNotReuseFirstAuthor()
    {
        string sha = new string('c', 64);
        string porcelain = sha + " 1 1 1\nauthor Alice\nauthor-mail <a@x>\nauthor-time 0\nauthor-tz +0000\nsummary one\nfilename a.txt\n\tone\n"
            + sha + " 2 2 1\nauthor Bob\nauthor-mail <b@x>\nauthor-time 0\nauthor-tz +0000\nsummary two\nfilename b.txt\n\ttwo\n";
        IReadOnlyList<BlameLineRecord> lines = GitBlameParser.ParseLines(porcelain.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.Equal(2, lines.Count);
        Assert.Equal(sha, lines[0].Sha);
        Assert.Equal(sha, lines[1].Sha);
        Assert.Equal("Alice", lines[0].AuthorName);
        Assert.Equal("Bob", lines[1].AuthorName);
        Assert.Equal("one", lines[0].Subject);
        Assert.Equal("two", lines[1].Subject);
        Assert.Equal(1, lines[0].OriginalLine);
        Assert.Equal(2, lines[1].OriginalLine);
        Assert.Equal("1970-01-01T00:00:00+00:00", lines[0].AuthorDate);
    }

    [Fact]
    public void Parse_AcceptsSha256Header()
    {
        string sha = new string('d', 64);
        string porcelain = sha + " 1 1 1\nauthor Ada\nauthor-mail <ada@x>\nauthor-time 0\nauthor-tz +0000\nsummary sha256\nfilename f.txt\n\tbody\n";
        ParsedChange? parsed = GitBlameParser.Parse(porcelain);
        Assert.NotNull(parsed);
        Assert.Equal(sha, parsed.Sha);
        Assert.Equal("Ada", parsed.AuthorName);
        Assert.DoesNotContain("body", parsed.Subject);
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
