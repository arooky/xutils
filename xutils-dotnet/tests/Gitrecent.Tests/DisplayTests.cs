using System.Text.Json;

namespace Gitrecent.Tests;

public partial class CliTests
{
    private const string DirectoryRaw = "中\e[31m\t\n\r\u202e";
    private const string DirectoryShown = @"中\x1b[31m\t\n\r\u202e";
    private const string Raw = DirectoryRaw + @"\n";
    private const string Shown = DirectoryShown + @"\\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HumanFieldsKeepLayoutAndMachineValues(bool verbose)
    {
        string path = Raw + "/文件";
        string sha = new('a', 40);
        var summary = GitLogParser.ToSummary("仓" + Raw, "分" + Raw, sha,
            new LogQuery(10, null, null, null, false, [], Group: "directory"),
            [new(sha, "作" + Raw, "邮" + Raw, "2026-01-02T00:00:00Z", "题" + Raw, [path])])
            with { Range = new RangeInfo("端" + Raw, sha, sha, false) };
        string text = summary.ToHumanBlock(color: false, verbose);
        foreach (string label in new[] { "仓", "分", "端", "作", "邮", "题" })
            Assert.Contains(label + Shown, text);
        Assert.Contains("1  " + Shown + "/文件\n", text);
        // 目录聚合在首个斜杠或反斜杠处切分，完整路径仍保留字面 \n。
        Assert.Equal(DirectoryRaw, Assert.Single(summary.Groups!).Name);
        Assert.Contains("directories\n1  1  " + DirectoryShown + "\n", text);
        Assert.DoesNotContain(Raw, text);
        Assert.Equal("1\t" + Shown + "/文件\n", summary.ToQuietText(terminal: true));
        Assert.Equal("1\t" + path + "\n", summary.ToQuietText(terminal: false));
        Assert.Contains("\e[1mcommits\e[0m", summary.ToHumanBlock(color: true, verbose));
        var item = Envelope(JsonOut.Envelope(summary)).GetProperty("result").GetProperty("commits")[0];
        Assert.Equal("题" + Raw, item.GetProperty("subject").GetString());
        Assert.Equal(path, item.GetProperty("files")[0].GetString());
    }

    [Fact]
    public void StagedAndRenamedPathsRemainJsonStrings()
    {
        var summary = new NetSummary("仓" + Raw, null, true, null, [], null,
            [new NetChange("R", "新" + Raw, "旧" + Raw, 99)], "staged");
        string text = summary.ToHuman(quiet: false, verbose: true);
        Assert.DoesNotContain('\u202e', text);
        Assert.DoesNotContain('\e', text);
        string[] rows = text.Split('\n');
        Assert.Equal(4, rows.Length);
        Assert.Equal("仓" + Raw, JsonDocument.Parse(rows[1][3..]).RootElement.GetString());
        string[] cells = rows[2].Split('\t');
        Assert.Equal("旧" + Raw, JsonDocument.Parse(cells[1]).RootElement.GetString());
        Assert.Equal("新" + Raw, JsonDocument.Parse(cells[2]).RootElement.GetString());
    }

    [Fact]
    public void InvalidGroupEscapesOnlyHumanDiagnostic()
    {
        var error = Run("--no-color", "--group", Raw);
        Assert.Equal(3, error.Exit);
        Assert.Empty(error.StdOut);
        Assert.Contains(Shown, error.StdErr);
        var json = Run("--json", "--group", Raw);
        Assert.Empty(json.StdErr);
        Assert.Contains(Raw, Envelope(json.StdOut).GetProperty("error").GetProperty("message").GetString());
    }
}
