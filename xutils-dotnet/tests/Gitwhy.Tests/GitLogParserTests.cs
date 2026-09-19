using Gitwhy;

namespace Gitwhy.Tests;

/// <summary>核心纯函数：log 文本解析与 numstat（与 I/O 分离）。</summary>
public class GitLogParserTests
{
    private static readonly char Us = GitLogParser.UnitSep;

    private static string Header(string sha, string name, string email, string date, string subject)
        => $"{sha}{Us}{name}{Us}{email}{Us}{date}{Us}{subject}";

    [Fact]
    public void Parse_Empty_ReturnsNull()
    {
        Assert.Null(GitLogParser.Parse(""));
        Assert.Null(GitLogParser.Parse("   "));
    }

    [Fact]
    public void Parse_SwallowsCrlf()
    {
        string sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string log = Header(sha, "Alice", "a@x", "2026-01-02T03:04:05+08:00", "init") + "\r\n12\t3\tREADME.md\r\n";
        ParsedChange? parsed = GitLogParser.Parse(log);
        Assert.NotNull(parsed);
        Assert.Equal(sha, parsed.Sha);
        Assert.Equal("init", parsed.Subject);
        Assert.Equal(12, parsed.Insertions);
        Assert.Equal(3, parsed.Deletions);
        Assert.Equal("Alice", parsed.AuthorName);
    }

    [Fact]
    public void Parse_BinaryNumstat_NullCounts()
    {
        string sha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        string log = Header(sha, "Bob", "b@x", "2026-01-02T00:00:00Z", "bin") + "\n-\t-\timage.png\n";
        ParsedChange? parsed = GitLogParser.Parse(log);
        Assert.NotNull(parsed);
        Assert.Null(parsed.Insertions);
        Assert.Null(parsed.Deletions);
        Assert.Equal("bin", parsed.Subject);
    }

    [Fact]
    public void Parse_MultipleNumstat_SumsNumeric()
    {
        string sha = "cccccccccccccccccccccccccccccccccccccccc";
        string log = Header(sha, "C", "c@x", "2026-01-02T00:00:00Z", "dir")
            + "\n4\t1\ta.txt\n2\t2\tb.txt\n";
        ParsedChange? parsed = GitLogParser.Parse(log);
        Assert.NotNull(parsed);
        Assert.Equal(6, parsed.Insertions);
        Assert.Equal(3, parsed.Deletions);
    }

    [Fact]
    public void Parse_PrettyOnly_NullCounts()
    {
        string sha = "dddddddddddddddddddddddddddddddddddddddd";
        string log = Header(sha, "D", "d@x", "2026-01-02T00:00:00Z", "merge");
        ParsedChange? parsed = GitLogParser.Parse(log);
        Assert.NotNull(parsed);
        Assert.Null(parsed.Insertions);
        Assert.Null(parsed.Deletions);
    }

    [Fact]
    public void CalendarDate_TakesPrefixBeforeT()
        => Assert.Equal("2026-09-17", GitLogParser.CalendarDate("2026-09-17T22:00:00+08:00"));

    [Fact]
    public void ToReport_ShortShaIsSeven()
    {
        var parsed = new ParsedChange(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "Alice",
            "a@x",
            "2026-01-02T03:04:05+08:00",
            "init",
            1,
            0);
        WhyReport report = GitLogParser.ToReport("README.md", "/repo", parsed, follow: false);
        Assert.Equal("aaaaaaa", report.ShortSha);
        Assert.Equal("README.md", report.Path);
        Assert.Equal("/repo", report.Repo);
        Assert.Equal(1, report.Insertions);
        Assert.False(report.Follow);
        Assert.Null(report.Line);
        Assert.Null(report.History);
        Assert.Null(report.Commits);
    }

    [Fact]
    public void ToReport_FollowFlag_RoundTrips()
    {
        var parsed = new ParsedChange(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "Alice",
            "a@x",
            "2026-01-02T03:04:05+08:00",
            "init",
            1,
            0);
        WhyReport report = GitLogParser.ToReport("README.md", "/repo", parsed, follow: true);
        Assert.True(report.Follow);
        Assert.Null(report.Line);
        Assert.Null(report.History);
    }

    [Fact]
    public void ParseAll_TwoCommits_KeepsOrderAndSeparateNumstat()
    {
        char us = GitLogParser.UnitSep;
        string sha1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string sha2 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        string log = $"{sha1}{us}A{us}a@x{us}2026-01-02T00:00:00Z{us}first\n4\t1\ta.txt\n"
            + $"{sha2}{us}B{us}b@x{us}2026-01-03T00:00:00Z{us}second\n2\t3\ta.txt\n";
        IReadOnlyList<ParsedChange> all = GitLogParser.ParseAll(log);
        Assert.Equal(2, all.Count);
        Assert.Equal(sha1, all[0].Sha);
        Assert.Equal("first", all[0].Subject);
        Assert.Equal(4, all[0].Insertions);
        Assert.Equal(1, all[0].Deletions);
        Assert.Equal(sha2, all[1].Sha);
        Assert.Equal("second", all[1].Subject);
        Assert.Equal(2, all[1].Insertions);
        Assert.Equal(3, all[1].Deletions);
    }

    [Fact]
    public void TryParseHistoryCount_RejectsZeroAndJunk()
    {
        Assert.False(GitLogParser.TryParseHistoryCount("0", out _));
        Assert.False(GitLogParser.TryParseHistoryCount("-1", out _));
        Assert.False(GitLogParser.TryParseHistoryCount("foo", out _));
        Assert.True(GitLogParser.TryParseHistoryCount("10", out int n));
        Assert.Equal(10, n);
    }

    [Fact]
    public void TryReadNumstat_RejectsPlainPath()
    {
        Assert.False(GitLogParser.TryReadNumstat("README.md", out _, out _));
    }
}
