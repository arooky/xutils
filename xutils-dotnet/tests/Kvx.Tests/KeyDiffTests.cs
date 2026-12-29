using System.Text.Json;

namespace Kvx.Tests;

[Collection("KvxConsole")]
public class KeyDiffTests
{
    private const string Marker = "kvx-synthetic-secret";

    private static CliResult Safe(CliResult result, int expected)
    {
        Assert.Equal(expected, result.Exit);
        Assert.DoesNotContain(Marker, result.StdOut);
        Assert.DoesNotContain(Marker, result.StdErr);
        return result;
    }

    private static JsonElement Body(CliResult result, int expected)
    {
        Safe(result, expected);
        Assert.Empty(result.StdErr);
        using var document = JsonDocument.Parse(result.StdOut);
        JsonElement envelope = document.RootElement.Clone();
        Assert.Equal("0.12.0", envelope.GetProperty("version").GetString());
        Assert.Equal("diff", envelope.GetProperty("command").GetString());
        Assert.Equal(expected == 0, envelope.GetProperty("ok").GetBoolean());
        return envelope;
    }

    [Fact]
    public void Examples_IgnoreValuesAndPreserveOrdinaryDiff()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string left = temp.Write("dev.env", $"PORT={Marker}-1\nPASSWORD=\n");
        string right = temp.Write("prod.env", $"PASSWORD={Marker}-2\nPORT={Marker}-3\n");
        string help = KvxCli.Run("diff", "--help").StdOut;
        Assert.Contains("kvx diff --keys-only dev.env prod.env", help);
        Assert.Contains("kvx diff --keys-only --json dev.env prod.env", help);
        CliResult human = Safe(KvxCli.Run("diff", "--keys-only", left, right), 0);
        Assert.Contains("仅比较键名和出现次数，一致", human.StdOut);
        Assert.Empty(human.StdErr);
        Assert.Equal(human, KvxCli.Run("diff", left, right, "-v", "--keys-only"));
        Assert.Empty(Safe(KvxCli.Run("-q", "-v", "diff", "--keys-only", left, right), 0).StdOut);
        JsonElement envelope = Body(KvxCli.Run("diff", "--keys-only", "--json", left, right), 0);
        Assert.Equal(JsonValueKind.Null, envelope.GetProperty("error").ValueKind);
        JsonElement result = envelope.GetProperty("result");
        Assert.True(result.GetProperty("keys_only").GetBoolean());
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.Empty(result.GetProperty("duplicates").EnumerateArray());
        JsonElement ordinary = Body(KvxCli.Run("--json", "diff", left, right), 1).GetProperty("result");
        Assert.False(ordinary.TryGetProperty("keys_only", out _));
        JsonElement changes = ordinary.GetProperty("different");
        Assert.Equal(2, changes.GetArrayLength());
        Assert.All(changes.EnumerateArray(), item =>
        {
            Assert.False(item.TryGetProperty("left", out _));
            Assert.False(item.TryGetProperty("right", out _));
        });
        CliResult revealed = KvxCli.Run("--json", "diff", "--reveal", left, right);
        Assert.Equal(1, revealed.Exit);
        Assert.Empty(revealed.StdErr);
        using var document = JsonDocument.Parse(revealed.StdOut);
        var first = document.RootElement.GetProperty("result").GetProperty("different")[0];
        Assert.Equal("PORT", first.GetProperty("key").GetString());
        Assert.Equal(Marker + "-1", first.GetProperty("left").GetString());
        Assert.Equal(Marker + "-3", first.GetProperty("right").GetString());
    }

    [Fact]
    public void MissingAndDuplicateCounts_AreOrderedAndNeverContainValues()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string left = temp.Write("dev.env", $"Z={Marker}\nB=a\nA=b\nA={Marker}\nB={Marker}\nD=y\nname=p\n");
        string right = temp.Write("prod.env", $"D=x\nD={Marker}\nB=z\nX=3\nX={Marker}\nNAME=o\n");
        var json = KvxCli.Run("--json", "diff", "--keys-only", left, right);
        Assert.Equal(json, KvxCli.Run("--json", "-v", "-q", "diff", left, "--keys-only", right));
        JsonElement envelope = Body(json, 1);
        Assert.Equal("not_identical", envelope.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = envelope.GetProperty("result");
        Assert.Equal(new[] { "duplicates", "identical", "keys_only", "only_left", "only_right" },
            result.EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal("""["Z","A","name"]""", result.GetProperty("only_left").GetRawText());
        Assert.Equal("""["X","NAME"]""", result.GetProperty("only_right").GetRawText());
        Assert.Equal("""
            [{"key":"B","left_count":2,"right_count":1},{"key":"A","left_count":2,"right_count":0},{"key":"D","left_count":1,"right_count":2},{"key":"X","left_count":0,"right_count":2}]
            """, result.GetProperty("duplicates").GetRawText());
        CliResult human = Safe(KvxCli.Run("-v", "diff", "--keys-only", left, right), 1);
        Assert.Contains("右侧缺少  A", human.StdOut);
        Assert.Contains("左侧缺少  X", human.StdOut);
        Assert.Contains("重复键  B  左 2 次  右 1 次", human.StdOut);
        Assert.Empty(human.StdErr);
        var quiet = Safe(KvxCli.Run("-q", "diff", "--keys-only", left, right), 1);
        Assert.Equal("-Z\n-A\n-name\n+X\n+NAME\n~B\n~D\n", quiet.StdOut);
    }

    [Theory]
    [InlineData("env", "[db]\nuser=kvx-synthetic-secret\n", "user=other\n")]
    [InlineData("toml", "[db]\nuser=\"kvx-synthetic-secret\"\n", "user=\"other\"\n")]
    [InlineData("yaml", "db:\n  user: kvx-synthetic-secret\n", "  user: other\n")]
    public void DuplicateCountsOnly_AreComparedAcrossDialects(string extension, string first, string repeated)
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string left = temp.Write("left." + extension, first + repeated);
        string right = temp.Write("right." + extension, first);
        var fields = Body(KvxCli.Run("--format", "auto", "diff", "--keys-only", "--json", left, right), 1)
            .GetProperty("result");
        Assert.Equal("""[{"key":"db.user","left_count":2,"right_count":1}]""", fields.GetProperty("duplicates").GetRawText());
        Assert.Equal(0, KvxCli.Run("diff", "--format", "auto", left, left).Exit);
        var equal = Body(KvxCli.Run("diff", "--keys-only", "--format", "auto", left, left, "--json"), 0);
        Assert.Equal(2, equal.GetProperty("result").GetProperty("duplicates")[0].GetProperty("right_count").GetInt32());
    }

    [Fact]
    public void StdinAndResponses_RespectTheLiteralBoundaryAndConflictBeforeReading()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string file = temp.Write("file.env", $"A={Marker}\n");
        string response = temp.Write("args.rsp", "diff --keys-only --json\n");
        Body(KvxCli.RunWithStdin("A=2\n", "@" + response, "-", file), 0);
        Body(KvxCli.RunWithStdin("A=2\n", "--json", "diff", "--keys-only", file, "-"), 0);
        foreach (string[] args in new string[][]
        {
            ["--reveal", "diff", "--keys-only", "-", "missing.env"],
            ["diff", "--keys-only", "--reveal", file, "-"],
            ["diff", "--keys-only", "-", "-"],
            ["diff", "--keys-only", "--format", "auto", "-", file],
            ["diff", "--keys-only", "--format", "auto", file, "missing.yml"],
            ["diff", "--keys-only=false", file, file],
        })
        {
            JsonElement error = Body(KvxCli.RunWithStdin("invalid", ["--json", .. args]), 2);
            Assert.Equal("usage", error.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, error.GetProperty("result").ValueKind);
        }
        Assert.Equal(2, KvxCli.Run("inspect", "--keys-only", file).Exit);
        Assert.Equal(2, KvxCli.Run("get", "--keys-only", file, "A").Exit);
        Assert.Equal(4, KvxCli.Run("diff", "--", "--keys-only", file).Exit);
    }

    [Theory]
    [InlineData("env", "kvx-synthetic-secret")]
    [InlineData("yaml", "a: [kvx-synthetic-secret]")]
    [InlineData("toml", "a=\"kvx-synthetic-secret")]
    public void InvalidConfiguration_NeitherStreamRevealsOriginalText(string extension, string input)
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string bad = temp.Write("bad." + extension, input);
        string good = temp.Write("good." + extension, "");
        string missing = Path.Combine(temp.Root, Marker + "." + extension);
        var human = Safe(KvxCli.Run("-v", "diff", "--format", "auto", "--keys-only", bad, missing), 3);
        Assert.Empty(human.StdOut);
        Assert.NotEmpty(human.StdErr);
        foreach (string[] pair in new string[][] { [bad, missing], [good, bad], [missing, bad] })
        {
            bool absent = pair[0] == missing;
            JsonElement envelope = Body(KvxCli.Run(["-v", "diff", "--format", "auto", "--keys-only", "--json", .. pair]), absent ? 4 : 3);
            Assert.Equal(absent ? "not_found" : "invalid_line", envelope.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, envelope.GetProperty("result").ValueKind);
        }
    }
}
