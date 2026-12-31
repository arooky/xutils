using System.Text.Json;

namespace Envx.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FileNames_LiteralDashAndPrefixedNames_RoundTripWithoutRevealingOtherValues(bool stdin)
    {
        using var dir = new TempDir();
        const string body = " - =\"sample\0one\"\r\n--demo=second\n-Name=\n";
        string path = stdin ? "-" : dir.WriteFile(".env", body);
        CliResult Read(params string[] args) => stdin
            ? RunPipe(Utf8NoBom.GetBytes(body), ["--file", path, .. args])
            : Run(["--file", path, .. args]);

        Assert.Equal("-\n--demo\n-Name\n", Read().StdOut);
        var list = Read("--json");
        Assert.Equal(0, list.Exit);
        Assert.Empty(list.StdErr);
        var variables = Envelope(list.StdOut).GetProperty("result").GetProperty("variables");
        Assert.Equal(new[] { "-", "--demo", "-Name" }, variables.EnumerateArray().Select(v => v.GetProperty("name").GetString()));
        Assert.All(variables.EnumerateArray(), v => Assert.False(v.TryGetProperty("value", out _)));

        var dash = Read("--json", "--", "-");
        Assert.Equal(0, dash.Exit);
        Assert.Empty(dash.StdErr);
        var found = Envelope(dash.StdOut).GetProperty("result");
        Assert.Equal("-", found.GetProperty("name").GetString());
        Assert.Equal("\"sample\0one\"", found.GetProperty("value").GetString());
        Assert.Equal("second\n", Read("-q", "--", "--demo").StdOut);
        var checks = Read("--check", "--", "-", "--demo", "-Name", "-");
        Assert.Equal(0, checks.Exit);
        Assert.Empty(checks.StdErr);
        Assert.Equal("non_empty\t-\nnon_empty\t--demo\nempty\t-Name\nnon_empty\t-\n", checks.StdOut);
    }

    [Theory]
    [InlineData("ENTRY\0ONE", "NUL")]
    [InlineData("\0ENTRY", "NUL")]
    [InlineData("ENTRY\0", "NUL")]
    [InlineData("", "empty key")]
    [InlineData(" \t", "empty key")]
    public void FileNames_InvalidKeyRejectsWholeSourceWithoutEcho(string key, string reason)
    {
        using var dir = new TempDir();
        string body = $"ENTRY=synthetic-first\r\n{key}=synthetic-invalid\r\n-=synthetic-last\n";
        string file = dir.WriteFile(".env", body);
        foreach (string path in new[] { file, "-" })
        {
            CliResult Read(params string[] args) => path == "-"
                ? RunPipe(Utf8NoBom.GetBytes(body), ["--file", path, .. args])
                : Run(["--file", path, .. args]);
            var human = Read();
            Assert.Equal(3, human.Exit);
            Assert.Empty(human.StdOut);
            Assert.Contains("line 2", human.StdErr);
            Assert.Contains(reason, human.StdErr);
            Assert.DoesNotContain("ENTRY", human.StdErr);
            Assert.DoesNotContain("synthetic", human.StdErr);
            foreach (string[] args in new string[][] { [], ["ENTRY"], ["--check", "ENTRY", "--", "-"] })
            {
                var r = Read(["--json", .. args]);
                Assert.Equal(3, r.Exit);
                Assert.Empty(r.StdErr);
                Assert.DoesNotContain("ENTRY", r.StdOut);
                Assert.DoesNotContain("synthetic", r.StdOut);
                var envelope = Envelope(r.StdOut);
                Assert.Equal(JsonValueKind.Null, envelope.GetProperty("result").ValueKind);
                Assert.Equal("invalid_line", envelope.GetProperty("error").GetProperty("code").GetString());
                Assert.Contains(reason, envelope.GetProperty("error").GetProperty("message").GetString());
            }
        }
    }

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
