using System.Text.Json;
using static Gitwhy.Tests.CliTests;

namespace Gitwhy.Tests;

public class DisplayTests
{
    private const string Raw = "中\e[31m\t\n\r\u202e\\n";
    private const string Shown = @"中\x1b[31m\t\n\r\u202e\\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsEscapeOnlyTheDisplayedFields(bool verbose)
    {
        string sha = new('a', 40);
        var item = new WhyCommit(sha, sha[..7], "作" + Raw, "邮" + Raw, "2026-01-02T00:00:00Z", "题" + Raw, 1, 0);
        var report = new WhyReport("路" + Raw, "仓", sha, item.ShortSha, item.AuthorName, item.AuthorEmail,
            item.CommittedAt, item.Subject, 1, 0, false, null, 1, [item]);
        var line = new LineAttribution(1, 1, sha, item.ShortSha, item.AuthorName, item.AuthorEmail,
            item.CommittedAt, item.Subject, "旧" + Raw);
        var range = new LineRangeReport(report.Path, "仓", sha, 1, 1, [line]);
        var comparison = new LineComparison(report.Path, "仓", sha, sha, 1, 1, true, true,
            [LineChange.Compare(1, line, line)]);
        string block = report.ToHumanBlock(false, verbose, false);
        string history = report.ToHistoryText(false, verbose, false);
        string lines = range.ToHumanText(false, verbose);
        string diff = comparison.ToText(false, verbose);
        foreach (string text in new[] { block, history, lines, diff })
        {
            Assert.DoesNotContain(Raw, text);
            Assert.Contains("作" + Shown, text);
            if (verbose) Assert.Contains("邮" + Shown, text);
        }
        foreach (string text in new[] { block, history, lines }) Assert.Contains("题" + Shown, text);
        foreach (string text in new[] { block, lines, diff }) Assert.Contains("路" + Shown, text);
        foreach (string text in new[] { lines, diff }) Assert.Contains("旧" + Shown, text);
        Assert.Contains("\e[36maaaaaaa\e[0m", report.ToHistoryText(true, false, false));
        using var json = JsonDocument.Parse(JsonOut.Envelope(range));
        var original = json.RootElement.GetProperty("result").GetProperty("lines")[0];
        Assert.Equal(item.Subject, original.GetProperty("subject").GetString());
        Assert.Equal(line.OriginalPath, original.GetProperty("original_path").GetString());
    }

    [Fact]
    public void ShowFilesQuotesBidiEvenWithoutOtherSpecialCharacters()
    {
        const string path = "左\u202e右";
        using var repo = new TempRepo();
        repo.Commit(path, "一行\n", "首次");
        var human = RunInCwd(repo.Root, "--no-color", "--show-files", path);
        Assert.Equal(0, human.Exit);
        Assert.DoesNotContain('\u202e', human.StdOut);
        Assert.Contains("path       \"左\\u202E右\"\n", human.StdOut);
        Assert.EndsWith("  \"左\\u202E右\"\n", human.StdOut);
    }

    [Fact]
    public void InvalidLineEscapesOnlyHumanDiagnostic()
    {
        var error = Run("--no-color", "--line", Raw, "file");
        Assert.Equal(3, error.Exit);
        Assert.Empty(error.StdOut);
        Assert.Contains(Shown, error.StdErr);
        var result = Run("--json", "--line", Raw, "file");
        Assert.Empty(result.StdErr);
        using var json = JsonDocument.Parse(result.StdOut);
        Assert.Contains(Raw, json.RootElement.GetProperty("error").GetProperty("message").GetString());
    }
}
