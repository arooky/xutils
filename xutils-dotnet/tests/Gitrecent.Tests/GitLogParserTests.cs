using Gitrecent;

namespace Gitrecent.Tests;

/// <summary>核心纯函数：log 文本解析、聚合排序、limit/days 校验（与 I/O 分离）。</summary>
public class GitLogParserTests
{
    private static readonly char Us = GitLogParser.UnitSep;

    private static string Header(string sha, string name, string email, string date, string subject)
        => $"{sha}{Us}{name}{Us}{email}{Us}{date}{Us}{subject}";

    [Fact]
    public void Parse_Empty_ReturnsNoCommits()
    {
        Assert.Empty(GitLogParser.Parse(""));
        Assert.Empty(GitLogParser.Parse("   "));
    }

    [Fact]
    public void Parse_SwallowsCrlf()
    {
        string sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string log = Header(sha, "Alice", "a@x", "2026-01-02T03:04:05+08:00", "init") + "\r\nREADME.md\r\n";
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Single(parsed);
        Assert.Equal(sha, parsed[0].Sha);
        Assert.Equal(["README.md"], parsed[0].Files);
        Assert.Equal("init", parsed[0].Subject);
    }

    [Fact]
    public void Parse_DedupesFilesInsideOneCommit()
    {
        string sha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        string log = Header(sha, "Bob", "b@x", "2026-01-02T00:00:00Z", "dup") + "\na.txt\na.txt\nb.txt\n";
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Equal(["a.txt", "b.txt"], parsed[0].Files);
    }

    [Fact]
    public void Parse_MultipleCommits_KeepOrder()
    {
        string a = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string b = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        string log =
            Header(a, "A", "a@x", "2026-09-16T00:00:00Z", "second") + "\nnewer.txt\n\n" +
            Header(b, "B", "b@x", "2026-09-15T00:00:00Z", "first") + "\nolder.txt\n";
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Equal(2, parsed.Length);
        Assert.Equal("second", parsed[0].Subject);
        Assert.Equal("first", parsed[1].Subject);
    }

    [Fact]
    public void ToSummary_AggregatesAuthorsAndFiles()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Alice", "a@x", "2026-01-02T00:00:00Z", "one", ["src/a.cs", "README.md"]),
            new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Bob", "b@x", "2026-01-01T00:00:00Z", "two", ["README.md"]),
            new("cccccccccccccccccccccccccccccccccccccccc", "Alice", "a@x", "2025-12-31T00:00:00Z", "three", ["src/a.cs"]),
        ];
        RecentSummary s = GitLogParser.ToSummary("/repo", "master", parsed[0].Sha, new LogQuery(10, 7, null, null, false, []), parsed);
        Assert.Equal(3, s.CommitCount);
        Assert.Equal(2, s.AuthorCount);
        Assert.Equal(2, s.FileCount);
        Assert.Equal("Alice", s.Authors[0].Name);
        Assert.Equal(2, s.Authors[0].Commits);
        Assert.Equal("Bob", s.Authors[1].Name);
        Assert.Equal(1, s.Authors[1].Commits);
        Assert.Equal("README.md", s.Files[0].Path);
        Assert.Equal(2, s.Files[0].Commits);
        Assert.Equal("src/a.cs", s.Files[1].Path);
        Assert.Equal(2, s.Files[1].Commits);
        Assert.Equal("aaaaaaa", s.Commits[0].ShortSha);
        Assert.Equal(7, s.Days);
        Assert.Null(s.Author);
    }

    [Fact]
    public void ToSummary_FileTieBreaksByOrdinalPath()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A", "a@x", "2026-01-01T00:00:00Z", "m", ["b.txt", "a.txt"]),
        ];
        RecentSummary s = GitLogParser.ToSummary("r", "main", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new LogQuery(10, null, null, null, false, []), parsed);
        Assert.Equal("a.txt", s.Files[0].Path);
        Assert.Equal("b.txt", s.Files[1].Path);
    }

    [Fact]
    public void CalendarDate_TakesIsoPrefix()
        => Assert.Equal("2026-09-16", GitLogParser.CalendarDate("2026-09-16T15:00:00+08:00"));

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    [InlineData(-1)]
    public void ValidateQuery_RejectsLimit(int limit)
    {
        GitrecentException e = Assert.Throws<GitrecentException>(() => GitLogParser.ValidateQuery(new LogQuery(limit, null, null, null, false, [])));
        Assert.Equal("invalid_limit", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(36501)]
    public void ValidateQuery_RejectsDays(int days)
    {
        GitrecentException e = Assert.Throws<GitrecentException>(() => GitLogParser.ValidateQuery(new LogQuery(10, days, null, null, false, [])));
        Assert.Equal("invalid_days", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void ValidateQuery_AcceptsDefaults()
        => GitLogParser.ValidateQuery(new LogQuery(GitLogParser.DefaultLimit, null, null, null, false, []));

    [Fact]
    public void QuietText_IsCountTabPath()
    {
        RecentSummary s = GitLogParser.ToSummary(
            "r", "m", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new LogQuery(10, null, null, null, false, []),
            [new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A", "a@x", "2026-01-01T00:00:00Z", "m", ["z.md"])]);
        Assert.Equal("1\tz.md\n", s.ToQuietText());
    }

    [Fact]
    public void HumanBlock_ContainsHeaderAndSections()
    {
        RecentSummary s = GitLogParser.ToSummary(
            @"I:\repo", "master", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", new LogQuery(10, null, null, null, false, []),
            [new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Rooky", "r@x", "2026-09-16T01:02:03+08:00", "hello", ["a.txt"])]);
        string text = s.ToHumanBlock(color: false, verbose: false);
        Assert.Contains("repo       I:\\repo", text);
        Assert.Contains("branch     master", text);
        Assert.Contains("head       aaaaaaa", text);
        Assert.Contains("commits\n", text);
        Assert.Contains("aaaaaaa  2026-09-16  Rooky  hello", text);
        Assert.Contains("Rooky <r@x>", text);
        Assert.Contains("a.txt", text);
        Assert.DoesNotContain("directories", text);
        Assert.DoesNotContain("\e[", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateQuery_RejectsBlankSince(string since)
    {
        GitrecentException e = Assert.Throws<GitrecentException>(
            () => GitLogParser.ValidateQuery(new LogQuery(10, null, since, null, false, [])));
        Assert.Equal("invalid_since", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void ValidateQuery_RejectsDaysAndSince()
    {
        GitrecentException e = Assert.Throws<GitrecentException>(
            () => GitLogParser.ValidateQuery(new LogQuery(10, 7, "yesterday", null, false, [])));
        Assert.Equal("usage", e.Code);
        Assert.Equal(ExitCodes.Usage, e.ExitCode);
    }

    [Fact]
    public void ToSummary_CopiesQueryFields()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A", "a@x", "2026-01-01T00:00:00Z", "m", ["a.txt"]),
        ];
        var query = new LogQuery(10, null, "2 weeks ago", "Alice", true, ["a.txt", "src"]);
        RecentSummary s = GitLogParser.ToSummary("r", "main", parsed[0].Sha, query, parsed);
        Assert.Equal("2 weeks ago", s.Since);
        Assert.True(s.FirstParent);
        Assert.Equal(["a.txt", "src"], s.Paths);
        Assert.Null(s.Days);
        Assert.Equal("Alice", s.Author);
        Assert.Null(s.Group);
        Assert.Null(s.Groups);
    }

    [Theory]
    [InlineData("README.md", "_")]
    [InlineData(".gitignore", "_")]
    [InlineData("src/a.cs", "src")]
    [InlineData("src\\a.cs", "src")]
    [InlineData("docs/tools/gitrecent.md", "docs")]
    [InlineData(".github/workflows/ci.yml", ".github")]
    [InlineData("", "_")]
    public void DirectoryGroupName_FirstSegmentOrTopLevel(string path, string expected)
        => Assert.Equal(expected, GitLogParser.DirectoryGroupName(path));

    [Fact]
    public void ToSummary_DirectoryGroups_FromSameParsedCommits()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A", "a@x", "2026-01-02T00:00:00Z", "one", ["src/a.cs", "README.md"]),
            new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "B", "b@x", "2026-01-01T00:00:00Z", "two", ["src/b.cs"]),
            new("cccccccccccccccccccccccccccccccccccccccc", "A", "a@x", "2025-12-31T00:00:00Z", "three", ["docs/x.md"]),
        ];
        RecentSummary s = GitLogParser.ToSummary(
            "/repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], GitLogParser.GroupDirectory),
            parsed);
        Assert.Equal(GitLogParser.GroupDirectory, s.Group);
        Assert.NotNull(s.Groups);
        Assert.Equal(3, s.Groups.Length);
        Assert.Equal("src", s.Groups[0].Name);
        Assert.Equal(2, s.Groups[0].Files);
        Assert.Equal(2, s.Groups[0].Commits);
        Assert.Equal("_", s.Groups[1].Name);
        Assert.Equal(1, s.Groups[1].Files);
        Assert.Equal(1, s.Groups[1].Commits);
        Assert.Equal("docs", s.Groups[2].Name);
        Assert.Equal(1, s.Groups[2].Files);
        Assert.Equal(1, s.Groups[2].Commits);
    }

    [Fact]
    public void ToSummary_WithoutGroup_LeavesGroupsNull()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A", "a@x", "2026-01-01T00:00:00Z", "m", ["src/a.cs"]),
        ];
        RecentSummary s = GitLogParser.ToSummary("r", "main", parsed[0].Sha, new LogQuery(10, null, null, null, false, []), parsed);
        Assert.Null(s.Group);
        Assert.Null(s.Groups);
    }

    [Fact]
    public void HumanBlock_WithDirectoryGroups_AppendsTable()
    {
        ParsedCommit[] parsed =
        [
            new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Rooky", "r@x", "2026-09-16T01:02:03+08:00", "hello", ["src/a.cs", "README.md"]),
        ];
        RecentSummary s = GitLogParser.ToSummary(
            @"I:\repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], GitLogParser.GroupDirectory),
            parsed);
        string text = s.ToHumanBlock(color: false, verbose: false);
        Assert.Contains("directories\n", text);
        int filesAt = text.IndexOf("files\n", StringComparison.Ordinal);
        int dirsAt = text.IndexOf("directories\n", StringComparison.Ordinal);
        Assert.True(dirsAt > filesAt);
        Assert.Contains("src", text[dirsAt..]);
        Assert.Contains("_\n", text[dirsAt..]);
    }

    [Fact]
    public void ValidateQuery_RejectsUnknownGroup()
    {
        GitrecentException e = Assert.Throws<GitrecentException>(
            () => GitLogParser.ValidateQuery(new LogQuery(10, null, null, null, false, [], "heatmap")));
        Assert.Equal("invalid_group", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void ValidateQuery_AcceptsDirectoryGroup()
        => GitLogParser.ValidateQuery(new LogQuery(10, null, null, null, false, [], GitLogParser.GroupDirectory));
}
