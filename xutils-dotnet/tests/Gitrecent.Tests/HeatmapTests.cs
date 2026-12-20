using System.Text.Json;

namespace Gitrecent.Tests;

/// <summary>
/// --heatmap：只消费已经选出的提交，按作者日期的原偏移日历日计数。
/// 仓库都是隔离的临时工作树。
/// </summary>
public partial class CliTests
{
    /// <summary>示例即契约：gitrecent --heatmap --json</summary>
    [Fact]
    public void Example_HeatmapJson_CountsSelectedCommitsByAuthorDay()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "a\n", "readme", date: "2024-01-01T10:00:00+08:00");
        repo.Commit("src/App.cs", "b\n", "source", date: "2024-01-01T23:00:00+08:00");
        repo.Commit("docs/guide.md", "c\n", "guide", date: "2024-01-03T08:00:00+08:00");

        CliResult json = RunInCwd(repo.Root, "--heatmap", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("0.11.0", Envelope(json.StdOut).GetProperty("version").GetString());
        Assert.Equal(3, result.GetProperty("commit_count").GetInt32());
        AssertHeatmap(result, ("2024-01-01", 2), ("2024-01-03", 1));
        Assert.Equal("2024-01-03T08:00:00+08:00", result.GetProperty("commits")[0].GetProperty("committed_at").GetString());
        JsonElement source = result.GetProperty("commits").EnumerateArray()
            .First(commit => commit.GetProperty("subject").GetString() == "source");
        Assert.Equal("2024-01-01T23:00:00+08:00", source.GetProperty("committed_at").GetString());

        CliResult human = RunInCwd(repo.Root, "--heatmap", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        int filesAt = human.StdOut.IndexOf("files\n", StringComparison.Ordinal);
        int heatAt = human.StdOut.IndexOf("heatmap\n", StringComparison.Ordinal);
        Assert.True(filesAt >= 0 && heatAt > filesAt);
        Assert.Contains("2024-01-01  2\n", human.StdOut);
        Assert.Contains("2024-01-03  1\n", human.StdOut);
        Assert.DoesNotContain("2024-01-02", human.StdOut);
    }

    [Fact]
    public void Heatmap_CrossTimezoneMidnight_UsesAuthorDateNotCommitter()
    {
        using var repo = new TempRepo();
        repo.Commit(
            "west.txt", "w\n", "west",
            date: "2026-01-01T23:30:00-05:00",
            committerDate: "2026-01-02T12:00:00+00:00");
        repo.Commit(
            "east.txt", "e\n", "east",
            date: "2026-01-02T00:30:00+09:00",
            committerDate: "2026-01-01T00:00:00Z");

        CliResult r = Run("--json", "--heatmap", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("commit_count").GetInt32());
        AssertHeatmap(result, ("2026-01-01", 1), ("2026-01-02", 1));
        JsonElement west = CommitBySubject(result, "west");
        JsonElement east = CommitBySubject(result, "east");
        Assert.Equal("2026-01-01T23:30:00-05:00", west.GetProperty("committed_at").GetString());
        Assert.Equal("2026-01-02T00:30:00+09:00", east.GetProperty("committed_at").GetString());
        Assert.StartsWith("2026-01-01", west.GetProperty("committed_at").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("2026-01-02", east.GetProperty("committed_at").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Heatmap_SameDayMultipleFilesAndFilelessCommit_CountOnceEach()
    {
        using var repo = new TempRepo();
        repo.Write("a.cs", "1\n");
        repo.Write("b.cs", "2\n");
        repo.Write("c.txt", "3\n");
        repo.Git("add", "--", "a.cs", "b.cs", "c.txt");
        repo.Git(
            ["commit", "-m", "three files"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["GIT_AUTHOR_DATE"] = "2024-05-01T09:00:00+08:00",
                ["GIT_COMMITTER_DATE"] = "2024-06-01T09:00:00+08:00",
            });
        repo.CommitEmpty("empty", date: "2024-05-01T18:00:00+08:00", committerDate: "2024-07-01T00:00:00Z");

        CliResult r = Run("--json", "--heatmap", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("commit_count").GetInt32());
        Assert.Equal(3, result.GetProperty("file_count").GetInt32());
        Assert.Equal(0, CommitBySubject(result, "empty").GetProperty("files").GetArrayLength());
        Assert.Equal(3, CommitBySubject(result, "three files").GetProperty("files").GetArrayLength());
        AssertHeatmap(result, ("2024-05-01", 2));
        Assert.Equal("2024-05-01T09:00:00+08:00", CommitBySubject(result, "three files").GetProperty("committed_at").GetString());
    }

    [Fact]
    public void Heatmap_EmptyRepo_IsEmptyArrayAndExit0()
    {
        using var repo = new TempRepo();
        string trace = NewTracePath();
        string? oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace);
            CliResult r = Run("--json", "--heatmap", repo.Root);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Equal("", r.StdErr);
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.Equal(JsonValueKind.Null, result.GetProperty("head").ValueKind);
            Assert.Equal(0, result.GetProperty("commit_count").GetInt32());
            AssertHeatmap(result);
            Assert.Equal(0, CountLogStarts(trace));

            CliResult human = Run("--heatmap", "--no-color", repo.Root);
            Assert.Equal(ExitCodes.Ok, human.Exit);
            Assert.Contains("commits    0\n", human.StdOut);
            Assert.EndsWith("heatmap\n", human.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace);
            DeleteTrace(trace);
        }
    }

    [Fact]
    public void Heatmap_FilterEmpty_IsEmptyArray_DefaultOmitsField()
    {
        using var repo = new TempRepo();
        repo.Commit("readme.txt", "t\n", "text", date: "2024-02-02T00:00:00Z");
        repo.CommitEmpty("empty", date: "2024-02-03T00:00:00Z");

        CliResult filtered = Run("--json", "--heatmap", "--extensions", "cs", repo.Root);
        Assert.Equal(ExitCodes.Ok, filtered.Exit);
        JsonElement filteredResult = Envelope(filtered.StdOut).GetProperty("result");
        Assert.Equal(0, filteredResult.GetProperty("commit_count").GetInt32());
        AssertHeatmap(filteredResult);

        CliResult plain = Run("--json", repo.Root);
        Assert.Equal(ExitCodes.Ok, plain.Exit);
        JsonElement plainResult = Envelope(plain.StdOut).GetProperty("result");
        Assert.False(plainResult.TryGetProperty("heatmap", out _));
        Assert.Equal(2, plainResult.GetProperty("commit_count").GetInt32());
        CliResult human = Run("--no-color", repo.Root);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.DoesNotContain("heatmap", human.StdOut);
    }

    [Fact]
    public void Heatmap_GroupExtensionsAndSince_DoNotFillWindow()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src cs", date: "2020-01-01T10:00:00+08:00");
        repo.Commit("docs/b.md", "b\n", "docs md", date: "2020-01-03T10:00:00+08:00");
        repo.Commit("src/c.cs", "c\n", "src again", date: "2020-01-03T18:00:00+08:00");
        repo.Commit("readme.txt", "t\n", "text", date: "2020-01-04T10:00:00+08:00");

        CliResult combined = Run(
            "--json", "--heatmap", "--group", "directory", "--extensions", "cs,md",
            "--since", "2019-06-01", repo.Root);
        Assert.Equal(ExitCodes.Ok, combined.Exit);
        JsonElement result = Envelope(combined.StdOut).GetProperty("result");
        Assert.Equal("directory", result.GetProperty("group").GetString());
        Assert.Equal(3, result.GetProperty("commit_count").GetInt32());
        Assert.Equal([".cs", ".md"], Strings(result.GetProperty("extensions")));
        AssertHeatmap(result, ("2020-01-01", 1), ("2020-01-03", 2));
        Assert.Contains(result.GetProperty("groups").EnumerateArray(), g => g.GetProperty("name").GetString() == "src");
        Assert.Contains(result.GetProperty("groups").EnumerateArray(), g => g.GetProperty("name").GetString() == "docs");
        Assert.DoesNotContain("readme.txt", FilePaths(result));

        CliResult limited = Run("--json", "--heatmap", "--limit", "1", repo.Root);
        Assert.Equal(ExitCodes.Ok, limited.Exit);
        JsonElement newest = Envelope(limited.StdOut).GetProperty("result");
        Assert.Equal(1, newest.GetProperty("commit_count").GetInt32());
        Assert.Equal("text", newest.GetProperty("commits")[0].GetProperty("subject").GetString());
        AssertHeatmap(newest, ("2020-01-04", 1));

        CliResult human = Run("--heatmap", "--group", "directory", "--extensions", "cs", "--no-color", repo.Root);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        int dirsAt = human.StdOut.IndexOf("directories\n", StringComparison.Ordinal);
        int heatAt = human.StdOut.IndexOf("heatmap\n", StringComparison.Ordinal);
        Assert.True(dirsAt >= 0 && heatAt > dirsAt);
        Assert.Contains("2020-01-01  1\n", human.StdOut);
        Assert.Contains("2020-01-03  1\n", human.StdOut);
        Assert.DoesNotContain("2020-01-02", human.StdOut);
        Assert.DoesNotContain("2020-01-04", human.StdOut);
    }

    [Fact]
    public void Heatmap_QuietStaysFileRanking_JsonWins()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "one", date: "2024-08-08T00:00:00Z");

        CliResult quiet = Run("-q", "--heatmap", "-v", repo.Root);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("1\tkeep.txt\n", quiet.StdOut);
        Assert.DoesNotContain("heatmap", quiet.StdOut);

        CliResult verbose = Run("-v", "--heatmap", "--no-color", repo.Root);
        Assert.Equal(ExitCodes.Ok, verbose.Exit);
        Assert.Contains("tester@example.com", verbose.StdOut);
        Assert.Contains("heatmap\n", verbose.StdOut);
        Assert.Contains("2024-08-08  1\n", verbose.StdOut);

        CliResult json = Run("--json", "-q", "--heatmap", repo.Root);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.StartsWith("{", json.StdOut, StringComparison.Ordinal);
        AssertHeatmap(Envelope(json.StdOut).GetProperty("result"), ("2024-08-08", 1));
    }

    [Fact]
    public void Heatmap_DoesNotAddLogCall()
    {
        using var repo = new TempRepo();
        repo.Commit("old.cs", "a\n", "old", date: "2021-01-01T00:00:00Z");
        repo.Commit("new.md", "b\n", "new", date: "2021-01-02T00:00:00Z");
        string withFlag = NewTracePath();
        string withoutFlag = NewTracePath();
        string? oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", withFlag);
            CliResult flagged = Run("--json", "--heatmap", "--limit", "1", "--extensions", "cs", repo.Root);
            Assert.Equal(ExitCodes.Ok, flagged.Exit);
            JsonElement flaggedResult = Envelope(flagged.StdOut).GetProperty("result");
            Assert.Equal(0, flaggedResult.GetProperty("commit_count").GetInt32());
            AssertHeatmap(flaggedResult);
            Assert.Equal(1, CountLogStarts(withFlag));
            string[] flaggedLog = LogArgv(withFlag);

            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", withoutFlag);
            CliResult plain = Run("--json", "--limit", "1", "--extensions", "cs", repo.Root);
            Assert.Equal(ExitCodes.Ok, plain.Exit);
            Assert.Equal(1, CountLogStarts(withoutFlag));
            string[] plainLog = LogArgv(withoutFlag);
            Assert.Equal(plainLog, flaggedLog);
            Assert.Contains("%aI", string.Join(" ", flaggedLog), StringComparison.Ordinal);
            Assert.DoesNotContain("%cI", string.Join(" ", flaggedLog), StringComparison.Ordinal);
            Assert.DoesNotContain(flaggedLog, arg => arg.Contains("heatmap", StringComparison.OrdinalIgnoreCase));
            AssertContiguous(flaggedLog, "-n", "1");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace);
            DeleteTrace(withFlag);
            DeleteTrace(withoutFlag);
        }
    }

    [Fact]
    public void GroupHeatmap_StillInvalidGroup()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "one");
        CliResult r = Run("--json", "--group", "heatmap", "--heatmap", repo.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_group", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
    }

    private static void AssertHeatmap(JsonElement result, params (string Date, int Commits)[] expected)
    {
        JsonElement heatmap = result.GetProperty("heatmap");
        Assert.Equal(JsonValueKind.Array, heatmap.ValueKind);
        (string Date, int Commits)[] actual = heatmap.EnumerateArray()
            .Select(day => (day.GetProperty("date").GetString() ?? "", day.GetProperty("commits").GetInt32()))
            .ToArray();
        Assert.Equal(expected, actual);
        int sum = actual.Sum(day => day.Commits);
        Assert.Equal(result.GetProperty("commit_count").GetInt32(), sum);
    }

    private static JsonElement CommitBySubject(JsonElement result, string subject)
        => result.GetProperty("commits").EnumerateArray().First(commit => commit.GetProperty("subject").GetString() == subject);

    private static string NewTracePath()
        => Path.Combine(Path.GetTempPath(), "gitrecent-heat-" + Guid.NewGuid().ToString("N"));

    private static void DeleteTrace(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string[] LogArgv(string tracePath)
        => ReadTraceArgv(tracePath).First(argv => argv.Contains("log", StringComparer.Ordinal));
}
