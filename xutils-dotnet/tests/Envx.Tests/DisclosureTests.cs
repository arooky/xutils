using System.Text.Json;

namespace Envx.Tests;

public partial class CliTests
{
    [Fact]
    public void List_Process_RevealIsExplicitAndNotImpliedByVerbosity()
    {
        var isolated = new Dictionary<string, string> { ["PUBLIC"] = "synthetic-value" };
        CliResult List(params string[] args) => RunExternal(null, true, null, false, 20_000, isolated, args);

        var verbose = List("-vv", "--target", "process");
        Assert.Equal(0, verbose.Exit);
        Assert.Contains("PUBLIC\n", verbose.StdOut);
        Assert.DoesNotContain("synthetic-value", verbose.StdOut + verbose.StdErr);

        var named = List("-q", "PUBLIC");
        Assert.Equal("synthetic-value\n", named.StdOut);
        var export = List("--target", "process", "--reveal");
        Assert.Equal(0, export.Exit);
        Assert.Contains("PUBLIC=synthetic-value\n", export.StdOut);
        Assert.Equal(verbose.StdOut, List("--reveal", "-q").StdOut);
    }

    [Fact]
    public void List_FileAndStdin_DefaultOmitsValues_RevealPreservesEmptyAndLiteralValues()
    {
        using var dir = new TempDir();
        const string body = "EMPTY=\nORDINARY=synthetic-value\nSPACE=   \n";
        string file = dir.WriteFile(".env", body);
        foreach (string path in new[] { file, "-" })
        {
            CliResult List(params string[] args) => path == "-"
                ? RunPipe(Utf8NoBom.GetBytes(body), ["--file", path, .. args])
                : Run(["--file", path, .. args]);

            var verbose = List("-v", "--json");
            Assert.Equal(0, verbose.Exit);
            Assert.DoesNotContain("synthetic-value", verbose.StdOut + verbose.StdErr);
            var names = Envelope(verbose.StdOut).GetProperty("result").GetProperty("variables");
            Assert.Equal(3, names.GetArrayLength());
            foreach (JsonElement item in names.EnumerateArray())
            {
                Assert.True(item.TryGetProperty("name", out _));
                Assert.False(item.TryGetProperty("value", out _));
            }

            Assert.Equal("EMPTY\nORDINARY\nSPACE\n", List().StdOut);
            Assert.Equal(body, List("--reveal").StdOut);
            var exported = List("--json", "--reveal", "-q");
            Assert.Equal(0, exported.Exit);
            JsonElement vars = Envelope(exported.StdOut).GetProperty("result").GetProperty("variables");
            Assert.Equal("", vars[0].GetProperty("value").GetString());
            Assert.Equal("synthetic-value", vars[1].GetProperty("value").GetString());
            Assert.Equal("   ", vars[2].GetProperty("value").GetString());
        }
    }

    [Theory]
    [InlineData("--file", "-", "KEY", "--reveal")]
    [InlineData("--file", "-", "--check", "--reveal", "KEY")]
    [InlineData("--names-from", "-", "--check", "--reveal")]
    [InlineData("--split", "--reveal", "PATH")]
    [InlineData("--reveal=false")]
    [InlineData("--reveal:yes")]
    public void Reveal_OnlyForListing_RejectsBeforeReadingInputs(params string[] args)
    {
        var rejected = Run(args);
        Assert.Equal(ExitCodes.Usage, rejected.Exit);
        Assert.Empty(rejected.StdOut);
        Assert.Contains("--reveal", rejected.StdErr);
    }
}
