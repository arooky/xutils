namespace Envx.Tests;

public partial class CliTests
{
    private const string RawName = "中文\e[31m\t\u202eX";
    private const string ShownName = @"中文\x1b[31m\t\u202eX";
    private const string LiteralName = @"中文\\x1b[31m\\t\\u202eX";

    [Fact]
    public void ListAndQuery_ProtectNamesValuesAndEntries_KeepRawPipes()
    {
        const string raw = "sample\e[0m\u2066\\n\t字";
        const string shown = @"sample\x1b[0m\u2066\\n\t字";
        using var dir = new TempDir();
        string path = dir.WriteFile(".env", $"{RawName}={raw}\n{ShownName}=hidden\n");
        CliResult Read(params string[] args) => Run(["--file", path, "--no-color", .. args]);

        var list = Read();
        Assert.Equal(0, list.Exit);
        Assert.Empty(list.StdErr);
        Assert.Equal($"{ShownName}\n{LiteralName}\n", list.StdOut);
        Assert.Equal(list.StdOut, Read("--reveal", "-q").StdOut);
        Assert.Equal($"{ShownName}={shown}\n{LiteralName}=hidden\n", Read("--reveal").StdOut);
        var items = Envelope(Read("--json").StdOut).GetProperty("result").GetProperty("variables");
        Assert.Equal(RawName, items[0].GetProperty("name").GetString());
        Assert.Equal(ShownName, items[1].GetProperty("name").GetString());
        Assert.All(items.EnumerateArray(), item => Assert.False(item.TryGetProperty("value", out _)));
        var revealed = Envelope(Read("--json", "--reveal").StdOut).GetProperty("result");
        Assert.Equal(raw, revealed.GetProperty("variables")[0].GetProperty("value").GetString());

        var single = Read(RawName);
        Assert.Equal(0, single.Exit);
        Assert.Equal($"name         {ShownName}\nexists       true\nvalue        {shown}\n", single.StdOut);
        Assert.Equal(raw + "\n", Read("-q", RawName).StdOut);
        Assert.Contains($"[01] {shown}", Read("--split", RawName).StdOut);
        Assert.Equal(raw + "\n", Read("--split", "-q", RawName).StdOut);
        Assert.Equal($"non_empty\t{ShownName}\nmissing\t{ShownName}?\n",
            Read("--check", RawName, RawName + "?").StdOut);
    }

    [Fact]
    public void MissingListNames_QuietAndCheckStayDistinct_JsonKeepsNames()
    {
        byte[] input = Utf8NoBom.GetBytes($"{RawName}\n{ShownName}\n");
        CliResult Read(params string[] args) => RunPipe(input, ["--check", "--names-from", "-", .. args]);
        var normal = Read();
        Assert.Equal(1, normal.Exit);
        Assert.Empty(normal.StdErr);
        Assert.Equal($"missing\t{ShownName}\nmissing\t{LiteralName}\n汇总\t总数 2，缺失 2，空值 0，通过 0\n", normal.StdOut);
        var quiet = Read("-q");
        Assert.Equal(1, quiet.Exit);
        Assert.Equal($"{ShownName}\n{LiteralName}\n", quiet.StdOut);
        var checks = Envelope(Read("--json").StdOut).GetProperty("result").GetProperty("checks");
        Assert.Equal(RawName, checks[0].GetProperty("name").GetString());
        Assert.Equal(ShownName, checks[1].GetProperty("name").GetString());
    }

    [Fact]
    public void UnknownTarget_EscapesOnlyHumanDiagnostic()
    {
        var error = Run("--no-color", "--target", RawName, "ENTRY");
        Assert.Equal(3, error.Exit);
        Assert.Empty(error.StdOut);
        Assert.Contains($"unknown target '{ShownName}'", error.StdErr);
        var json = Envelope(Run("--json", "--target", RawName, "ENTRY").StdOut);
        Assert.Equal($"unknown target '{RawName}'", json.GetProperty("error").GetProperty("message").GetString());
    }
}
