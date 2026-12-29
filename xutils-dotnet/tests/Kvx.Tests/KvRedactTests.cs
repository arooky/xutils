using System.Text.Json;

namespace Kvx.Tests;

[Collection("KvxConsole")]
public class KvRedactTests
{
    private const string Marker = "D01_PRIVATE_SYNTHETIC_CONFIG";

    [Theory]
    [InlineData("PASSWORD")]
    [InlineData("DB_PASSWORD")]
    [InlineData("api_key")]
    [InlineData("APIKEY")]
    [InlineData("TOKEN")]
    [InlineData("database.password")]
    [InlineData("DB_HOST")]
    [InlineData("RETRY")]
    public void Inspect_NoGuessingFromKeyNames(string key)
    {
        string input = $"{key}=first-secret\n{key}={Marker}\n";
        foreach (string[] flags in new string[][] { [], ["-v"], ["-q"], ["--json"], ["--json", "-v"] })
        {
            CliResult r = KvxCli.RunWithStdin(input, [.. flags, "inspect", "-"]);
            Assert.Equal(0, r.Exit);
            Assert.Empty(r.StdErr);
            Assert.DoesNotContain("first-secret", r.StdOut);
            Assert.DoesNotContain("D01_PRIVATE", r.StdOut);
            Assert.Contains(key, r.StdOut);
            if (!flags.Contains("--json")) continue;
            using var doc = JsonDocument.Parse(r.StdOut);
            var entry = doc.RootElement.GetProperty("result").GetProperty("entries")[0];
            Assert.False(entry.TryGetProperty("value", out _));
            Assert.Equal(2, entry.GetProperty("occurrences").GetInt32());
            Assert.Equal(2, entry.GetProperty("line").GetInt32());
        }
    }

    [Fact]
    public void ChangedToken_OnlyRevealIncludesValues_KeysOnlyIgnoresChanges()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string a = tmp.Write("a.env", $"TOKEN={Marker}_A\n");
        string b = tmp.Write("b.env", $"TOKEN={Marker}_B\n");
        foreach (string[] flags in new string[][] { [], ["-v"], ["-q"], ["--json"], ["--json", "-v"] })
        {
            CliResult diff = KvxCli.Run(["diff", a, b, .. flags]);
            CliResult keys = KvxCli.Run(["diff", "--keys-only", a, b, .. flags]);
            Assert.Equal(1, diff.Exit);
            Assert.Equal(0, keys.Exit);
            Assert.DoesNotContain("D01_PRIVATE", diff.StdOut + diff.StdErr + keys.StdOut + keys.StdErr);
            Assert.Contains("TOKEN", diff.StdOut);
            if (!flags.Contains("--json")) continue;
            using var doc = JsonDocument.Parse(diff.StdOut);
            var change = doc.RootElement.GetProperty("result").GetProperty("different")[0];
            Assert.Equal("TOKEN", change.GetProperty("key").GetString());
            Assert.False(change.TryGetProperty("left", out _));
            Assert.False(change.TryGetProperty("right", out _));
        }
        CliResult raw = KvxCli.Run("diff", a, b, "--reveal", "--json");
        Assert.Equal(1, raw.Exit);
        Assert.Contains(Marker + "_A", raw.StdOut);
        Assert.Contains(Marker + "_B", raw.StdOut);
    }
}
