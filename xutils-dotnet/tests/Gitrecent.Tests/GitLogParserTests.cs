using System.Text.Json;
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
        Assert.Contains(@"repo       I:\\repo", text);
        Assert.Contains("branch     master", text);
        Assert.Contains("head       aaaaaaa", text);
        Assert.Contains("commits\n", text);
        Assert.Contains("aaaaaaa  2026-09-16  Rooky  hello", text);
        Assert.Contains("Rooky <r@x>", text);
        Assert.Contains("a.txt", text);
        Assert.DoesNotContain("directories", text);
        Assert.DoesNotContain("heatmap", text);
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

    /// <summary>
    /// 转义序列取自本机 git log --name-only（core.quotepath=false 仍会引用引号、反斜杠和控制字符）。
    /// 命令级用例再用真实仓库复核，这里只锁反引用映射。
    /// </summary>
    [Fact]
    public void Parse_UnquotesGitCStylePath()
    {
        string sha = new string('c', 40);
        string log = Header(sha, "A", "a@x", "2026-01-02T00:00:00Z", "weird") + "\n"
            + "\"qdir/a\\\"b.txt\"\n"
            + "\"qdir/a\\tb.txt\"\n"
            + "\"qdir/a\\nb.txt\"\n"
            + "\"qdir/a\\\\b.txt\"\n"
            + "\"qdir/a\\037b.txt\"\n"
            + "\"\\344\\270\\255.txt\"\n";
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Single(parsed);
        Assert.Equal(
            new[]
            {
                "qdir/a\"b.txt",
                "qdir/a\tb.txt",
                "qdir/a\nb.txt",
                "qdir/a\\b.txt",
                "qdir/a\u001fb.txt",
                "中.txt",
            },
            parsed[0].Files);
        Assert.Equal("qdir", GitLogParser.DirectoryGroupName(parsed[0].Files[0]));
        Assert.Equal("qdir", GitLogParser.DirectoryGroupName(parsed[0].Files[4]));
    }

    /// <summary>
    /// core.quotepath=false 时，Git 在一对引号里混写原样 Unicode 与转义。
    /// 该行形状来自本机 git log --name-only（quotepath=false）："中文\t.txt"。
    /// </summary>
    [Fact]
    public void Parse_UnquotesLiteralUnicodeMixedWithEscapes()
    {
        string sha = new string('f', 40);
        string emoji = "\U0001F600";
        string log = Header(sha, "A", "a@x", "2026-01-02T00:00:00Z", "mix") + "\n"
            + "\"中文\\t.txt\"\n"
            + "\"中\\t文.txt\"\n"
            + "\"\\344\\270\\255文\\t2.txt\"\n"
            + "\"qdir/a\\\"b\\t.txt\"\n"
            + "\"qdir/a\\\\b\\011.txt\"\n"
            + "\"" + emoji + "\\t.txt\"\n";
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Equal(
            new[]
            {
                "中文\t.txt",
                "中\t文.txt",
                "中文\t2.txt",
                "qdir/a\"b\t.txt",
                "qdir/a\\b\t.txt",
                emoji + "\t.txt",
            },
            Assert.Single(parsed).Files);
    }

    [Fact]
    public void Parse_RejectsIllegalEscapeAndLoneSurrogateInsideQuotes()
    {
        string sha = new string('a', 40);
        string illegal = Header(sha, "A", "a@x", "2026-01-02T00:00:00Z", "bad") + "\n\"\\q.txt\"\n";
        GitrecentException badEscape = Assert.Throws<GitrecentException>(() => GitLogParser.Parse(illegal));
        Assert.Equal("git_failed", badEscape.Code);
        Assert.Equal(1, badEscape.ExitCode);
        Assert.DoesNotContain("\\q", badEscape.Message);

        string lone = Header(sha, "A", "a@x", "2026-01-02T00:00:00Z", "bad") + "\n\"\uD800\\t.txt\"\n";
        GitrecentException badSurrogate = Assert.Throws<GitrecentException>(() => GitLogParser.Parse(lone));
        Assert.Equal("git_failed", badSurrogate.Code);
        Assert.Equal(1, badSurrogate.ExitCode);
    }

    [Fact]
    public void Parse_AuthorAndSubjectKeepUnitSeparator()
    {
        string sha = new string('d', 40);
        string log = Header(sha, "Ada\u001fLovelace", "ada@example.com", "2026-01-02T00:00:00Z", "sub\u001fject");
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Single(parsed);
        Assert.Equal("Ada\u001fLovelace", parsed[0].AuthorName);
        Assert.Equal("ada@example.com", parsed[0].AuthorEmail);
        Assert.Equal("2026-01-02T00:00:00Z", parsed[0].AuthorDate);
        Assert.Equal("sub\u001fject", parsed[0].Subject);
        Assert.Empty(parsed[0].Files);
    }

    [Fact]
    public void UnbornHead_RequiresKnownEmptyMessage()
    {
        Assert.True(GitProcess.IsUnbornHead(128, "", "fatal: Needed a single revision\n"));
        Assert.True(GitProcess.IsUnbornHead(128, "", "fatal: your current branch 'master' does not have any commits yet\n"));
        Assert.False(GitProcess.IsUnbornHead(128, "", "fatal: bad object HEAD\n"));
        Assert.False(GitProcess.IsUnbornHead(128, "", "fatal: your current branch appears to be broken\n"));
        Assert.False(GitProcess.IsUnbornHead(128, "", ""));
        Assert.False(GitProcess.IsUnbornHead(0, new string('a', 40), ""));
        Assert.False(GitProcess.IsUnbornHead(1, new string('a', 40), "fatal: bad object HEAD\n"));
        Assert.False(GitProcess.IsUnbornHead(
            128,
            "",
            "warning: ignoring broken ref refs/heads/main\nfatal: Needed a single revision\n"));
    }

    [Fact]
    public void Parse_RejectsUnterminatedGitQuote()
    {
        string sha = new string('e', 40);
        string log = Header(sha, "A", "a@x", "2026-01-02T00:00:00Z", "bad") + "\n\"unterminated\n";
        GitrecentException e = Assert.Throws<GitrecentException>(() => GitLogParser.Parse(log));
        Assert.Equal("git_failed", e.Code);
        Assert.Equal(1, e.ExitCode);
        Assert.DoesNotContain("unterminated", e.Message);
    }

    [Fact]
    public void NormalizeExtensions_TrimsLeadingDotLowercasesAndDedupesFirstSeen()
    {
        Assert.Null(GitLogParser.NormalizeExtensions(null));
        string[] normalized = GitLogParser.NormalizeExtensions(" .CS , md, .cs ,CS,.GZ ,.md ")!;
        Assert.Equal([".cs", ".md", ".gz"], normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",")]
    [InlineData("cs,")]
    [InlineData("cs,,md")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".tar.gz")]
    [InlineData("tar.gz")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("*.cs")]
    [InlineData("cs*")]
    [InlineData("a?b")]
    [InlineData("[cs]")]
    [InlineData("cs]")]
    public void NormalizeExtensions_RejectsEmptyDotPathAndGlob(string csv)
    {
        GitrecentException e = Assert.Throws<GitrecentException>(() => GitLogParser.NormalizeExtensions(csv));
        Assert.Equal("invalid_extensions", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Theory]
    [InlineData(".gitignore", null)]
    [InlineData("notes.", null)]
    [InlineData("readme", null)]
    [InlineData("archive.tar.gz", ".gz")]
    [InlineData("pkg/archive.tar.gz", ".gz")]
    [InlineData("Src/File.CS", ".CS")]
    [InlineData("dir/.hidden.txt", ".txt")]
    [InlineData("dir/.gitignore", null)]
    [InlineData("foo\\bar.cs", ".cs")]
    [InlineData("dir/a\\b.txt", ".txt")]
    [InlineData("a.b.", ".b.")]
    public void FileExtension_LastInteriorDot_SlashSegmentsOnly(string path, string? expected)
        => Assert.Equal(expected, GitLogParser.FileExtension(path));

    [Fact]
    public void FilterCommits_NullKeepsEmptyFileCommit_SpecifiedDropsIt()
    {
        ParsedCommit empty = new(new string('a', 40), "A", "a@x", "2026-01-01T00:00:00Z", "merge", []);
        Assert.Same(empty, Assert.Single(GitLogParser.FilterCommits([empty], null)));
        Assert.Empty(GitLogParser.FilterCommits([empty], [".cs"]));
    }

    [Fact]
    public void ToSummary_ExtensionsFilterFeedsAuthorsFilesAndGroups()
    {
        ParsedCommit[] parsed =
        [
            new(new string('a', 40), "Ada", "ada@x", "2026-01-03T00:00:00Z", "mixed", ["src/a.cs", "docs/b.md", ".gitignore"]),
            new(new string('b', 40), "Bea", "bea@x", "2026-01-02T00:00:00Z", "only md", ["docs/c.MD"]),
            new(new string('c', 40), "Ada", "ada@x", "2026-01-01T00:00:00Z", "empty", []),
        ];
        var filtered = new LogQuery(2, null, null, null, false, ["src"], GitLogParser.GroupDirectory, [".cs"]);
        RecentSummary hit = GitLogParser.ToSummary("/repo", "master", "HEADSHA", filtered, parsed);
        Assert.NotNull(hit.Extensions);
        Assert.Equal([".cs"], hit.Extensions);
        Assert.Equal(2, hit.Limit);
        Assert.Equal(["src"], hit.Paths);
        Assert.Equal("HEADSHA", hit.Head);
        Assert.Equal(1, hit.CommitCount);
        Assert.Equal("mixed", hit.Commits[0].Subject);
        Assert.Equal(["src/a.cs"], hit.Commits[0].Files);
        Assert.Equal("Ada", Assert.Single(hit.Authors).Name);
        Assert.Equal(1, hit.Authors[0].Commits);
        Assert.Equal("src/a.cs", Assert.Single(hit.Files).Path);
        Assert.NotNull(hit.Groups);
        GroupItem only = Assert.Single(hit.Groups);
        Assert.Equal("src", only.Name);
        Assert.Equal(1, only.Files);
        Assert.Equal(1, only.Commits);

        RecentSummary plain = GitLogParser.ToSummary(
            "/repo", "master", "HEADSHA",
            new LogQuery(10, null, null, null, false, [], GitLogParser.GroupDirectory),
            parsed);
        Assert.Null(plain.Extensions);
        Assert.Equal(3, plain.CommitCount);
        Assert.Empty(plain.Commits[2].Files);
        Assert.Equal(2, plain.AuthorCount);
        Assert.Contains(plain.Groups!, g => g.Name == "_" && g.Files == 1);
        Assert.Contains(plain.Groups!, g => g.Name == "docs" && g.Files == 2 && g.Commits == 2);
    }

    [Fact]
    public void Envelope_OmitsExtensionsUnlessSpecified()
    {
        ParsedCommit[] parsed =
        [
            new(new string('a', 40), "A", "a@x", "2026-01-01T00:00:00Z", "m", ["src/a.cs", "readme"]),
        ];
        string absent = JsonOut.Envelope(GitLogParser.ToSummary(
            "r", "main", parsed[0].Sha, new LogQuery(10, null, null, null, false, []), parsed));
        using JsonDocument without = JsonDocument.Parse(absent);
        Assert.Equal("0.13.1", without.RootElement.GetProperty("version").GetString());
        Assert.False(without.RootElement.GetProperty("result").TryGetProperty("range", out _));
        Assert.False(without.RootElement.GetProperty("result").TryGetProperty("heatmap", out _));
        Assert.False(without.RootElement.GetProperty("result").TryGetProperty("extensions", out _));
        Assert.Equal(1, without.RootElement.GetProperty("result").GetProperty("commit_count").GetInt32());

        string present = JsonOut.Envelope(GitLogParser.ToSummary(
            "r", "main", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], Extensions: [".cs"]),
            parsed));
        using JsonDocument with = JsonDocument.Parse(present);
        JsonElement result = with.RootElement.GetProperty("result");
        Assert.Equal(".cs", result.GetProperty("extensions")[0].GetString());
        Assert.Equal("src/a.cs", result.GetProperty("commits")[0].GetProperty("files")[0].GetString());
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.False(result.TryGetProperty("heatmap", out _));
    }

    [Fact]
    public void ToSummary_Heatmap_KeepsAuthorCalendarDayAndSkipsEmptyDates()
    {
        ParsedCommit[] parsed =
        [
            new(new string('a', 40), "A", "a@x", "2026-01-02T00:30:00+09:00", "local-next", ["a.txt", "b.txt", "c.txt"]),
            new(new string('b', 40), "B", "b@x", "2026-01-01T23:30:00-05:00", "local-prev", ["d.txt"]),
            new(new string('c', 40), "C", "c@x", "2026-01-01T16:00:00+08:00", "same-day", []),
            new(new string('d', 40), "D", "d@x", "2026-01-03T01:00:00Z", "later", ["e.cs"]),
        ];
        RecentSummary summary = GitLogParser.ToSummary(
            "/repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], Heatmap: true),
            parsed);

        Assert.Equal(4, summary.CommitCount);
        Assert.NotNull(summary.Heatmap);
        Assert.Equal(
            [("2026-01-01", 2), ("2026-01-02", 1), ("2026-01-03", 1)],
            summary.Heatmap.Select(day => (day.Date, day.Commits)).ToArray());
        Assert.Equal(summary.CommitCount, summary.Heatmap.Sum(day => day.Commits));
        Assert.Equal("2026-01-02T00:30:00+09:00", summary.Commits[0].CommittedAt);
        Assert.DoesNotContain(summary.Heatmap, day => day.Date == "2026-01-04");

        RecentSummary filtered = GitLogParser.ToSummary(
            "/repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], Extensions: [".cs"], Heatmap: true),
            parsed);
        HeatmapDay only = Assert.Single(filtered.Heatmap!);
        Assert.Equal("2026-01-03", only.Date);
        Assert.Equal(1, only.Commits);
        Assert.Equal(1, filtered.CommitCount);

        RecentSummary absent = GitLogParser.ToSummary(
            "/repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, []),
            parsed);
        Assert.Null(absent.Heatmap);
        Assert.Equal(4, absent.CommitCount);
    }

    [Fact]
    public void ToSummary_Heatmap_EmptySelectionIsEmptyArray()
    {
        RecentSummary summary = GitLogParser.ToSummary(
            "/repo", "master", null,
            new LogQuery(10, null, null, null, false, [], Heatmap: true),
            []);
        Assert.NotNull(summary.Heatmap);
        Assert.Empty(summary.Heatmap);
        Assert.Equal(0, summary.CommitCount);
        string json = JsonOut.Envelope(summary);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement heatmap = doc.RootElement.GetProperty("result").GetProperty("heatmap");
        Assert.Equal(JsonValueKind.Array, heatmap.ValueKind);
        Assert.Equal(0, heatmap.GetArrayLength());
    }

    [Fact]
    public void HumanBlock_AppendsHeatmapAfterDirectories_QuietStaysFileRanking()
    {
        ParsedCommit[] parsed =
        [
            new(new string('a', 40), "A", "a@x", "2026-01-03T00:00:00+08:00", "new", ["src/a.cs"]),
            new(new string('b', 40), "A", "a@x", "2026-01-01T00:00:00+08:00", "old", ["README.md", "docs/b.md"]),
        ];
        RecentSummary summary = GitLogParser.ToSummary(
            "/repo", "master", parsed[0].Sha,
            new LogQuery(10, null, null, null, false, [], GitLogParser.GroupDirectory, Heatmap: true),
            parsed);
        string text = summary.ToHumanBlock(color: false, verbose: true);
        int filesAt = text.IndexOf("files\n", StringComparison.Ordinal);
        int dirsAt = text.IndexOf("directories\n", StringComparison.Ordinal);
        int heatAt = text.IndexOf("heatmap\n", StringComparison.Ordinal);
        Assert.True(filesAt >= 0 && dirsAt > filesAt && heatAt > dirsAt);
        Assert.Contains("2026-01-01  1\n", text);
        Assert.Contains("2026-01-03  1\n", text);
        Assert.Equal("1\tREADME.md\n1\tdocs/b.md\n1\tsrc/a.cs\n", summary.ToQuietText());
        Assert.DoesNotContain("heatmap", summary.ToQuietText());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("A..")]
    [InlineData("..B")]
    [InlineData("A...B")]
    [InlineData("A..B..C")]
    [InlineData("A..B C..D")]
    [InlineData("only-one")]
    public void ParseRangeExpression_RejectsMalformed(string? expression)
    {
        GitrecentException e = Assert.Throws<GitrecentException>(() => GitLogParser.ParseRangeExpression(expression));
        Assert.Equal("invalid_range", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void ParseRangeExpression_SplitsOneTwoDotRange()
    {
        RangeEndpoints range = GitLogParser.ParseRangeExpression("  base .. HEAD^{/fix bug}  ");
        Assert.Equal("base .. HEAD^{/fix bug}", range.Expression);
        Assert.Equal("base", range.From);
        Assert.Equal("HEAD^{/fix bug}", range.To);
    }

    [Fact]
    public void TakeCandidates_ExplicitLimitSetsTruncatedBeforeALaterFilter()
    {
        ParsedCommit[] parsed = Many(5);
        (ParsedCommit[] kept, bool truncated) = GitLogParser.TakeCandidates(parsed, 2, completeCap: 100);
        Assert.True(truncated);
        Assert.Equal(2, kept.Length);
        Assert.Equal("c0", kept[0].Subject);
        Assert.Equal("c1", kept[1].Subject);

        (ParsedCommit[] exact, bool full) = GitLogParser.TakeCandidates(parsed, 5, completeCap: 1);
        Assert.False(full);
        Assert.Equal(5, exact.Length);
    }

    [Fact]
    public void TakeCandidates_CompleteModeRejectsOverCapWithoutPartial()
    {
        GitrecentException e = Assert.Throws<GitrecentException>(
            () => GitLogParser.TakeCandidates(Many(3), limit: null, completeCap: 2));
        Assert.Equal("range_too_large", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);

        (ParsedCommit[] kept, bool truncated) = GitLogParser.TakeCandidates(Many(2), limit: null, completeCap: 2);
        Assert.False(truncated);
        Assert.Equal(2, kept.Length);
    }

    [Fact]
    public void ToSummary_RangeNullLimitAndOmittedWhenAbsent()
    {
        ParsedCommit[] parsed = Many(1);
        var query = new LogQuery(null, null, null, null, false, []);
        var range = new RangeInfo("base..topic", new string('a', 40), new string('b', 40), Truncated: true);
        RecentSummary summary = GitLogParser.ToSummary("/repo", "topic", new string('c', 40), query, parsed, range);
        Assert.Null(summary.Limit);
        Assert.NotNull(summary.Range);
        Assert.True(summary.Range.Truncated);
        Assert.Equal("base..topic", summary.Range.Expression);
        string text = summary.ToHumanBlock(color: false, verbose: false);
        Assert.Contains("range      base..topic\n", text);
        Assert.Contains("status     truncated\n", text);
        Assert.DoesNotContain("range", summary.ToQuietText());
        Assert.Contains("branch     topic", text);
        Assert.Contains(new string('c', 7), text);

        string json = JsonOut.Envelope(summary);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement result = doc.RootElement.GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
        Assert.Equal("base..topic", result.GetProperty("range").GetProperty("expression").GetString());
        Assert.True(result.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.NotEqual(
            result.GetProperty("head").GetString(),
            result.GetProperty("range").GetProperty("to_sha").GetString());
    }

    private static ParsedCommit[] Many(int count)
    {
        var parsed = new ParsedCommit[count];
        for (int i = 0; i < count; i++)
        {
            parsed[i] = new ParsedCommit(
                new string((char)('a' + (i % 6)), 40),
                "A",
                "a@x",
                "2026-01-01T00:00:00Z",
                "c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["a.txt"]);
        }
        return parsed;
    }
}
