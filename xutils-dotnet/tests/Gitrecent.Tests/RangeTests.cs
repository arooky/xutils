using System.Globalization;
using System.Text.Json;

namespace Gitrecent.Tests;

/// <summary>
/// --range：临时仓库上的两点范围。不在 xutils 本仓制造提交。
/// </summary>
public partial class CliTests
{
    /// <summary>示例即契约：gitrecent --range base..topic --json</summary>
    [Fact]
    public void Example_RangeJson_BetweenBranches()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "base\n", "base commit");
        repo.Git("branch", "base");
        repo.Git("checkout", "-b", "topic", "base");
        repo.Commit("topic.txt", "topic\n", "topic commit");

        CliResult json = RunInCwd(repo.Root, "--range", "base..topic", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("topic commit", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("topic.txt", result.GetProperty("commits")[0].GetProperty("files")[0].GetString());
        JsonElement range = result.GetProperty("range");
        Assert.Equal("base..topic", range.GetProperty("expression").GetString());
        Assert.False(range.GetProperty("truncated").GetBoolean());
        Assert.Equal(repo.GitCapture("rev-parse", "--verify", "--end-of-options", "base^{commit}").Trim(), range.GetProperty("from_sha").GetString());
        Assert.Equal(repo.GitCapture("rev-parse", "--verify", "--end-of-options", "topic^{commit}").Trim(), range.GetProperty("to_sha").GetString());
        Assert.Equal("topic", result.GetProperty("branch").GetString());

        CliResult human = RunInCwd(repo.Root, "--range", "base..topic", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("range      base..topic\n", human.StdOut);
        Assert.Contains("status     complete\n", human.StdOut);
        Assert.Contains("topic commit", human.StdOut);

        CliResult quiet = RunInCwd(repo.Root, "-q", "--range", "base..topic");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("1\ttopic.txt\n", quiet.StdOut);
    }

    [Fact]
    public void Range_SameEndpoint_IsEmptySuccess()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "only");
        CliResult r = Run("--json", "--range", "master..master", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("commit_count").GetInt32());
        Assert.Equal(0, result.GetProperty("commits").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
        Assert.False(result.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.Equal(result.GetProperty("range").GetProperty("from_sha").GetString(), result.GetProperty("range").GetProperty("to_sha").GetString());
    }

    [Fact]
    public void Range_ReverseAndNonAncestor_DoesNotRequireParenthood()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "base");
        repo.Git("branch", "base");
        repo.Commit("b.txt", "b\n", "on-master");
        repo.Git("checkout", "-b", "topic", "base");
        repo.Commit("c.txt", "c\n", "on-topic");

        CliResult masterSide = Run("--json", "--range", "topic..master", repo.Root);
        Assert.Equal(ExitCodes.Ok, masterSide.Exit);
        Assert.Equal("on-master", Assert.Single(Envelope(masterSide.StdOut).GetProperty("result").GetProperty("commits").EnumerateArray()).GetProperty("subject").GetString());

        CliResult topicSide = Run("--json", "--range", "master..topic", repo.Root);
        Assert.Equal(ExitCodes.Ok, topicSide.Exit);
        Assert.Equal("on-topic", Assert.Single(Envelope(topicSide.StdOut).GetProperty("result").GetProperty("commits").EnumerateArray()).GetProperty("subject").GetString());

        CliResult ancestor = Run("--json", "--range", "topic..base", repo.Root);
        Assert.Equal(ExitCodes.Ok, ancestor.Exit);
        Assert.Equal(0, Envelope(ancestor.StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());
    }

    [Fact]
    public void Range_Merge_FirstParentFollowsGit()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "root");
        repo.Git("branch", "base");
        repo.Git("branch", "side");
        repo.Commit("b.txt", "b\n", "mainline");
        repo.Git("checkout", "side");
        repo.Commit("c.txt", "c\n", "side");
        repo.Git("checkout", "master");
        repo.Git("merge", "--no-ff", "-m", "merge", "side");

        string[] all = Subjects(Run("--json", "--range", "base..master", repo.Root));
        Assert.Contains("mainline", all);
        Assert.Contains("side", all);
        Assert.Contains("merge", all);
        Assert.DoesNotContain("root", all);

        string[] first = Subjects(Run("--json", "--range", "base..master", "--first-parent", repo.Root));
        Assert.Contains("mainline", first);
        Assert.Contains("merge", first);
        Assert.DoesNotContain("side", first);
    }

    [Fact]
    public void Range_AnnotatedTag_PeelsToCommit()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "tagged");
        repo.Git("tag", "-a", "v1", "-m", "note");
        repo.Commit("b.txt", "b\n", "later");
        string tagObject = repo.GitCapture("rev-parse", "--verify", "v1").Trim();
        string commit = repo.GitCapture("rev-parse", "--verify", "v1^{commit}").Trim();
        Assert.NotEqual(tagObject, commit);

        CliResult r = Run("--json", "--range", "v1..master", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement range = Envelope(r.StdOut).GetProperty("result").GetProperty("range");
        Assert.Equal(commit, range.GetProperty("from_sha").GetString());
        Assert.NotEqual(tagObject, range.GetProperty("from_sha").GetString());
        Assert.Equal("later", Assert.Single(Envelope(r.StdOut).GetProperty("result").GetProperty("commits").EnumerateArray()).GetProperty("subject").GetString());
    }

    [Fact]
    public void Range_Sha256_UsesFullOid()
    {
        using var repo = new TempRepo(sha256: true);
        repo.Commit("a.txt", "a\n", "first");
        string first = repo.GitCapture("rev-parse", "--verify", "HEAD").Trim();
        repo.Commit("b.txt", "b\n", "second");
        Assert.Equal(64, first.Length);

        CliResult r = Run("--json", "--range", first + "..HEAD", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(64, result.GetProperty("range").GetProperty("from_sha").GetString()!.Length);
        Assert.Equal(64, result.GetProperty("range").GetProperty("to_sha").GetString()!.Length);
        Assert.Equal(first, result.GetProperty("range").GetProperty("from_sha").GetString());
        Assert.Equal("second", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal(64, result.GetProperty("commits")[0].GetProperty("sha").GetString()!.Length);
    }

    [Theory]
    [InlineData("..HEAD")]
    [InlineData("HEAD..")]
    [InlineData("HEAD...HEAD")]
    [InlineData("a..b..c")]
    [InlineData("a..b c..d")]
    public void Range_BadSyntax_Is3BeforeGit(string expression)
    {
        string missing = Path.Combine(Path.GetTempPath(), "gitrecent-range-missing-" + Guid.NewGuid().ToString("N"));
        CliResult r = Run("--json", "--range", expression, missing);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_range", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
    }

    [Fact]
    public void Range_MissingValue_IsUsage()
    {
        CliResult r = Run("--range");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--range", r.StdErr);
    }

    [Fact]
    public void Range_RepeatedFlag_IsInvalidRange()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "one");
        CliResult r = Run("--json", "--range", "master..master", "--range", "master..HEAD", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_range", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Range_UnresolvableEndpoint_Is3()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "a\n", "one");
        CliResult missing = Run("--json", "--range", "no-such-ref..HEAD", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, missing.Exit);
        Assert.Equal("invalid_range", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult blob = Run("--json", "--range", "HEAD:README.md..HEAD", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, blob.Exit);
        Assert.Equal("invalid_range", Envelope(blob.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult plain = Run("--json", "--range", "master..HEAD", Path.Combine(Path.GetTempPath(), "gitrecent-not-repo-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(ExitCodes.NotFound, plain.Exit);
        Assert.Equal("not_found", Envelope(plain.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Range_PlainDirectory_StaysNotARepo()
    {
        string dir = Directory.CreateTempSubdirectory("gitrecent-plain-range-").FullName;
        try
        {
            CliResult r = Run("--json", "--range", "master..HEAD", dir);
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            Assert.Equal("not_a_repo", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Range_DefaultComplete_ExceedsTenAndLeavesLegacyLimit()
    {
        using var repo = new TempRepo();
        repo.Commit("f.txt", "0\n", "c00");
        for (int i = 1; i <= 12; i++)
        {
            repo.Commit("f.txt", i.ToString(CultureInfo.InvariantCulture) + "\n", "c" + i.ToString("00", CultureInfo.InvariantCulture));
        }

        CliResult legacy = Run("--json", repo.Root);
        JsonElement legacyResult = Envelope(legacy.StdOut).GetProperty("result");
        Assert.Equal(10, legacyResult.GetProperty("limit").GetInt32());
        Assert.Equal(10, legacyResult.GetProperty("commit_count").GetInt32());
        Assert.False(legacyResult.TryGetProperty("range", out _));

        CliResult full = Run("--json", "--range", "HEAD~12..HEAD", repo.Root);
        Assert.Equal(ExitCodes.Ok, full.Exit);
        JsonElement result = Envelope(full.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
        Assert.Equal(12, result.GetProperty("commit_count").GetInt32());
        Assert.False(result.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.Equal("c12", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("c01", result.GetProperty("commits")[11].GetProperty("subject").GetString());
    }

    [Fact]
    public void Range_ExplicitLimit_TruncatesBeforeExtensions()
    {
        using var repo = new TempRepo();
        repo.Commit("root.txt", "r\n", "root");
        repo.Git("branch", "base");
        repo.Commit("a.cs", "1\n", "cs1", date: "2024-01-01T00:00:00Z");
        repo.Commit("b.txt", "2\n", "txt", date: "2024-01-02T00:00:00Z");
        repo.Commit("c.cs", "3\n", "cs2", date: "2024-01-03T00:00:00Z");

        CliResult limited = Run("--json", "--range", "base..HEAD", "--limit", "2", repo.Root);
        JsonElement limitedResult = Envelope(limited.StdOut).GetProperty("result");
        Assert.Equal(2, limitedResult.GetProperty("limit").GetInt32());
        Assert.True(limitedResult.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.Equal("cs2", limitedResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("txt", limitedResult.GetProperty("commits")[1].GetProperty("subject").GetString());

        CliResult filtered = Run("--json", "--range", "base..HEAD", "--limit", "2", "--extensions", "cs", repo.Root);
        JsonElement filteredResult = Envelope(filtered.StdOut).GetProperty("result");
        Assert.True(filteredResult.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.Equal(1, filteredResult.GetProperty("commit_count").GetInt32());
        Assert.Equal("cs2", filteredResult.GetProperty("commits")[0].GetProperty("subject").GetString());

        CliResult exact = Run("--json", "--range", "base..HEAD", "--limit", "3", repo.Root);
        JsonElement exactResult = Envelope(exact.StdOut).GetProperty("result");
        Assert.Equal(3, exactResult.GetProperty("commit_count").GetInt32());
        Assert.False(exactResult.GetProperty("range").GetProperty("truncated").GetBoolean());

        CliResult low = Run("--json", "--range", "base..HEAD", "--limit", "0", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, low.Exit);
        Assert.Equal("invalid_limit", Envelope(low.StdOut).GetProperty("error").GetProperty("code").GetString());
        CliResult high = Run("--json", "--range", "base..HEAD", "--limit", "1001", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, high.Exit);
        Assert.Equal("invalid_limit", Envelope(high.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Range_FilterCanEmptyTheSelection()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "text");
        repo.Git("branch", "base");
        repo.Commit("b.txt", "b\n", "more");
        CliResult r = Run("--json", "--range", "base..HEAD", "--extensions", "cs", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("commit_count").GetInt32());
        Assert.False(result.GetProperty("range").GetProperty("truncated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("limit").ValueKind);
    }

    [Fact]
    public void Range_SpecialPathspec_StaysLiteral()
    {
        using var repo = new TempRepo();
        repo.Commit("root.txt", "r\n", "root");
        repo.Git("branch", "base");
        repo.Commit("a..b", "dot\n", "dotted");
        repo.Commit("my file.txt", "space\n", "spaced");
        repo.Commit("src/keep.md", "md\n", "markdown");

        Assert.Equal("dotted", OnlySubject(Run("--json", "--range", "base..HEAD", repo.Root, "--", "a..b")));
        Assert.Equal("spaced", OnlySubject(Run("--json", "--range", "base..HEAD", repo.Root, "--", "my file.txt")));
        Assert.Equal("markdown", OnlySubject(Run("--json", "--range", "base..HEAD", repo.Root, "--", ":(glob)src/*.md")));
    }

    [Fact]
    public void Range_AuthorSinceAndGroupShareOneCandidateSet()
    {
        using var repo = new TempRepo();
        repo.Commit("root.txt", "r\n", "root", date: "2024-01-01T00:00:00Z");
        repo.Git("branch", "base");
        repo.Commit("src/a.cs", "a\n", "ada-cs", name: "Ada", email: "ada@example.com", date: "2024-02-01T00:00:00Z");
        repo.Commit("docs/b.md", "b\n", "bea-md", name: "Bea", email: "bea@example.com", date: "2024-03-01T00:00:00Z");
        repo.Git("checkout", "-b", "elsewhere", "base");

        CliResult r = Run(
            "--json", "--range", "base..master", "--author", "Ada", "--since", "2024-01-15",
            "--extensions", "cs", "--group", "directory", "--heatmap", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("elsewhere", result.GetProperty("branch").GetString());
        Assert.NotEqual(result.GetProperty("head").GetString(), result.GetProperty("range").GetProperty("to_sha").GetString());
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("ada-cs", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("src", Assert.Single(result.GetProperty("groups").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("2024-02-01", Assert.Single(result.GetProperty("heatmap").EnumerateArray()).GetProperty("date").GetString());
        Assert.Equal(".cs", result.GetProperty("extensions")[0].GetString());
    }

    [Fact]
    public void Range_TooManyCommits_DoesNotEmitPartialSummary()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "0\n", "MARKER_SHOULD_NOT_LEAK");
        repo.Git("branch", "base");
        repo.Commit("a.txt", "1\n", "one");
        repo.Commit("a.txt", "2\n", "two");
        repo.Commit("a.txt", "3\n", "three");
        int old = GitLogParser.MaxRangeCommits;
        try
        {
            GitLogParser.MaxRangeCommits = 2;
            CliResult r = Run("--json", "--range", "base..HEAD", repo.Root);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Equal("", r.StdErr);
            JsonElement env = Envelope(r.StdOut);
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("range_too_large", env.GetProperty("error").GetProperty("code").GetString());
            Assert.DoesNotContain("MARKER_SHOULD_NOT_LEAK", r.StdOut);
            Assert.DoesNotContain("\"commits\"", r.StdOut);
        }
        finally
        {
            GitLogParser.MaxRangeCommits = old;
        }
    }

    [Fact]
    public void Range_OutputCap_OnRealGitDoesNotEmitSummary()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", new string('M', 180));
        repo.Git("branch", "base");
        repo.Commit("b.txt", "b\n", new string('Z', 180));
        int old = GitProcess.MaxRangeOutputBytes;
        try
        {
            GitProcess.MaxRangeOutputBytes = 96;
            CliResult r = Run("--no-color", "--range", "base..HEAD", repo.Root);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Equal("", r.StdOut);
            Assert.Contains("range exceeds 100000 commits or 64MiB", r.StdErr);
            Assert.DoesNotContain(new string('Z', 40), r.StdOut);
            Assert.DoesNotContain(new string('Z', 40), r.StdErr);
        }
        finally
        {
            GitProcess.MaxRangeOutputBytes = old;
        }
    }

    [Fact]
    public void Range_ProductCaps_StayAtDocumentedLimits()
    {
        Assert.Equal(100_000, GitLogParser.DefaultMaxRangeCommits);
        Assert.Equal(100_000, GitLogParser.MaxRangeCommits);
        Assert.Equal(64 * 1024 * 1024, GitProcess.DefaultMaxRangeOutputBytes);
        Assert.Equal(64 * 1024 * 1024, GitProcess.MaxRangeOutputBytes);
    }

    private static string[] Subjects(CliResult result)
    {
        Assert.Equal(ExitCodes.Ok, result.Exit);
        return Envelope(result.StdOut).GetProperty("result").GetProperty("commits").EnumerateArray()
            .Select(commit => commit.GetProperty("subject").GetString()!)
            .ToArray();
    }

    private static string OnlySubject(CliResult result)
    {
        string[] subjects = Subjects(result);
        return Assert.Single(subjects);
    }
}
