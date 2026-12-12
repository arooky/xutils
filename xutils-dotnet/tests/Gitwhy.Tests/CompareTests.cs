using System.Text.Json;
using static Gitwhy.Tests.CliTests;

namespace Gitwhy.Tests;

public class CompareTests
{
    private static JsonElement Compare(TempRepo repo, string path, string from, string to, string lines, params string[] more)
    {
        var r = RunInCwd(repo.Root, ["--compare", from, "--revision", to, "--lines", lines, "--json", ..more, "--", path]);
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("PRIVATE-CONTENT", r.StdOut);
        using var doc = JsonDocument.Parse(r.StdOut);
        var result = doc.RootElement.GetProperty("result");
        Assert.Equal(repo.RevParse(from), result.GetProperty("from_revision").GetString());
        Assert.Equal(repo.RevParse(to), result.GetProperty("to_revision").GetString());
        Assert.Equal("line_number", result.GetProperty("alignment").GetString());
        return result.Clone();
    }

    private static string[] Statuses(JsonElement result) =>
        result.GetProperty("changes").EnumerateArray().Select(row => row.GetProperty("status").GetString()!).ToArray();

    [Fact]
    public void HelpExampleAndOutputModes()
    {
        using var repo = new TempRepo();
        const string path = "README.md";
        repo.Commit(path, "one\nold\n", "first");
        repo.Commit(path, "one\nPRIVATE-CONTENT\nnew\n", "second");
        repo.Write(path, "uncommitted\n");
        var args = new[] { "--compare", "HEAD~1", "--lines", "1:2", path };
        var text = RunInCwd(repo.Root, args);
        Assert.Equal(0, text.Exit);
        Assert.Contains("归属相同", text.StdOut);
        Assert.Contains("归属变化", text.StdOut);
        Assert.DoesNotContain("PRIVATE-CONTENT", text.StdOut);
        var verbose = RunInCwd(repo.Root, [..args, "-v"]);
        Assert.Contains(GitTestIsolation.AuthorEmail, verbose.StdOut);
        var quiet = RunInCwd(repo.Root, [..args, "-q"]);
        var rows = quiet.StdOut.TrimEnd().Split('\n');
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(4, row.Split('\t').Length));
        Assert.StartsWith("1\tunchanged\t", rows[0]);
        Assert.StartsWith("2\tchanged\t", rows[1]);
        var result = Compare(repo, path, "HEAD~1", "HEAD", "1:4");
        Assert.Equal(new[] { "unchanged", "changed", "after_only", "missing" }, Statuses(result));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("changes")[2].GetProperty("before").ValueKind);
        Assert.Equal(new[] { "before_only", "missing" }, Statuses(Compare(repo, path, "HEAD", "HEAD~1", "3:4")));
        Assert.Equal(new[] { "unchanged" }, Statuses(Compare(repo, path, "HEAD", "HEAD", "2:2")));
    }

    [Fact]
    public void EmptyFileMissingFileAndLiteralPath()
    {
        using var repo = new TempRepo();
        repo.Commit("other", "init\n", "initial");
        const string path = "-文 [x]";
        repo.Commit(path, "", "empty");
        repo.Commit(path, "PRIVATE-CONTENT\n", "content");
        var result = Compare(repo, path, "HEAD~2", "HEAD~1", "1:1");
        Assert.False(result.GetProperty("before_exists").GetBoolean());
        Assert.True(result.GetProperty("after_exists").GetBoolean());
        Assert.Equal(new[] { "missing" }, Statuses(result));
        Assert.Equal(new[] { "after_only" }, Statuses(Compare(repo, path, "HEAD~1", "HEAD", "1:1")));
        Assert.Equal(new[] { "before_only" }, Statuses(Compare(repo, path, "HEAD", "HEAD~2", "1:1")));
        var missing = RunInCwd(repo.Root, "--compare", "HEAD", "--lines", "1:1", "--json", "absent");
        Assert.Equal(4, missing.Exit);
        Assert.Contains("no_history", missing.StdOut);
    }

    [Fact]
    public void InsertionComparesPositionsAndRespectsLimits()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a", "a\nb\n", "initial");
        repo.Commit("src/a", "x\na\nb\n", "insert");
        var result = Compare(repo, "src/a", "HEAD~1", "HEAD", "2:3");
        Assert.Equal(new[] { "changed", "after_only" }, Statuses(result));
        Assert.Equal(1, result.GetProperty("changes")[0].GetProperty("after").GetProperty("original_line").GetInt32());
        Assert.Equal(3, RunInCwd(repo.Root, "--compare", "HEAD", "--lines", "1:2", "src").Exit);
        Assert.Equal(3, RunInCwd(repo.Root, "--compare", "no-such-revision", "--lines", "1:2", "src/a").Exit);
        var limited = RunInCwdLimited(repo.Root, 128, "--json", "--compare", "HEAD~1", "--lines", "1:2", "src/a");
        Assert.Equal(3, limited.Exit);
        Assert.Contains("output_limit", limited.StdOut);
        Assert.DoesNotContain("changes", limited.StdOut);
    }

    [Theory]
    [InlineData("--line", "1")]
    [InlineData("--stat")]
    [InlineData("--history", "2")]
    [InlineData("--follow")]
    [InlineData("--show-files")]
    public void InvalidCombinationFailsBeforeGit(params string[] flags)
    {
        Assert.Equal(2, Run("--compare", "HEAD", "file").Exit);
        Assert.Equal(2, Run(["--compare", "HEAD", "--lines", "1:1", ..flags, "file"]).Exit);
    }
}
