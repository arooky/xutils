using System.Text;
using System.Text.Json;

namespace Envx.Tests;

public partial class CliTests
{
    [Fact]
    public void NamesFrom_HelpExamples_CheckOnlyProcessAndCountDuplicates()
    {
        using var dir = new TempDir();
        using var present = new EnvVar(UniqueName(), "synthetic-only");
        using var empty = new EnvVar(UniqueName(), "", empty: true);
        string missing = UniqueName();
        string input = $"\ufeff{present.Name}\r\n{empty.Name}\n{missing}\r\n{present.Name}";
        dir.WriteFile("names.txt", input);
        var help = Run("--help");
        Assert.Contains("envx --check --names-from names.txt", help.StdOut);
        Assert.Contains("envx --check --non-empty --names-from - --json", help.StdOut);
        var human = RunIn(dir.Root, "--check", "--names-from", "names.txt");
        Assert.Equal(1, human.Exit);
        Assert.Empty(human.StdErr);
        Assert.Equal($"non_empty\t{present.Name}\nempty\t{empty.Name}\nmissing\t{missing}\nnon_empty\t{present.Name}\n" +
                     "汇总\t总数 4，缺失 1，空值 1，通过 3\n", human.StdOut);

        var pipe = RunPipe("ENVX_SMOKE_PRESENT\nENVX_EMPTY\nENVX_ABSENT\nENVX_SMOKE_PRESENT\n"u8.ToArray(),
            new Dictionary<string, string> { ["ENVX_EMPTY"] = "" },
            "--check", "--non-empty", "--names-from", "-", "--json");
        Assert.Equal(1, pipe.Exit);
        Assert.Empty(pipe.StdErr);
        Assert.DoesNotContain("synthetic-present", pipe.StdOut);
        var envelope = Envelope(pipe.StdOut);
        Assert.False(envelope.GetProperty("ok").GetBoolean());
        Assert.Equal("check_failed", envelope.GetProperty("error").GetProperty("code").GetString());
        var result = envelope.GetProperty("result");
        Assert.Equal("process", result.GetProperty("target").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("file").ValueKind);
        Assert.True(result.GetProperty("non_empty").GetBoolean());
        var summary = result.GetProperty("summary");
        Assert.Equal(4, summary.EnumerateObject().Count());
        Assert.Equal(4, summary.GetProperty("total").GetInt32());
        Assert.Equal(1, summary.GetProperty("missing").GetInt32());
        Assert.Equal(1, summary.GetProperty("empty").GetInt32());
        Assert.Equal(2, summary.GetProperty("passed").GetInt32());
        var checks = result.GetProperty("checks").EnumerateArray().ToArray();
        Assert.Equal(new[] { "non_empty", "empty", "missing", "non_empty" }, checks.Select(x => x.GetProperty("state").GetString()));
        Assert.Equal(new[] { true, false, false, true }, checks.Select(x => x.GetProperty("passed").GetBoolean()));
        Assert.All(checks, x => Assert.Equal(3, x.EnumerateObject().Count()));
    }

    [Fact]
    public void NamesFrom_QuietVerboseAndLiteralNames()
    {
        using var dir = new TempDir();
        using var value = new EnvVar(UniqueName(), "  ");
        string file = dir.WriteFile("名称 清单.txt", value.Name + "\n");
        var passed = Run("--names-from=" + file, "--non-empty", "-v", "--check");
        Assert.Equal(0, passed.Exit);
        Assert.Equal($"non_empty\t{value.Name}\n汇总\t总数 1，缺失 0，空值 0，通过 1\nsource\tprocess\n", passed.StdOut);
        Assert.Empty(passed.StdErr);
        var quiet = Run("--check", "--names-from", file, "-v", "-q");
        Assert.Equal(0, quiet.Exit);
        Assert.Empty(quiet.StdOut);
        Assert.Empty(quiet.StdErr);
        var words = RunPipe("ENVX_SMOKE_PRESENT\n--file\n#TEST\n ENVX_MISSING \n--file\n"u8.ToArray(),
            "--check", "--names-from", "-", "-q", "-v");
        Assert.Equal(1, words.Exit);
        Assert.Equal("--file\n#TEST\n ENVX_MISSING \n--file\n", words.StdOut);
        Assert.Empty(words.StdErr);
        dir.WriteFile("-", value.Name);
        Assert.Equal(0, RunIn(dir.Root, "--check", "--names-from", "./-").Exit);
    }

    [Theory]
    [InlineData("-", "单独的 -")]
    [InlineData("bad\0name", "NUL")]
    [InlineData(" ", "empty")]
    public void NamesFrom_ReportsBadLineAndReason(string name, string reason)
    {
        var failure = Assert.Throws<EnvxException>(() => EnvNameList.Parse($"GOOD\n{name}\n"));
        Assert.Equal("invalid_name", failure.Code);
        Assert.Contains("第 2 行", failure.Message);
        Assert.Contains(reason, failure.Message);
        Assert.DoesNotContain("bad", failure.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\ufeff")]
    [InlineData("\n")]
    [InlineData("NAME\n\n")]
    [InlineData("NAME\n\t\n")]
    [InlineData("NAME\n-\n")]
    [InlineData("NAME\nA\0B")]
    [InlineData("NAME\nB\rC")]
    [InlineData("NAME\nC\r")]
    [InlineData("NAME\nENVX_BAD=private-sentinel")]
    public void NamesFrom_InvalidNameNeverProducesPartialChecks(string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        var result = RunPipe(data, "--check", "--names-from", "-", "--json", "-v");
        Assert.Equal(3, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.DoesNotContain("private-sentinel", result.StdOut);
        Assert.DoesNotContain("ENVX_BAD", result.StdOut);
        var error = Envelope(result.StdOut);
        Assert.Equal("invalid_name", error.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, error.GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("--names-from", "-")]
    [InlineData("--check", "--names-from", "-", "MORE=private-sentinel")]
    [InlineData("--check", "--names-from", "-", "--target", "process")]
    [InlineData("--check", "--names-from", "-", "--file", "-")]
    [InlineData("--check", "--names-from", "-", "--split")]
    [InlineData("--check", "--names-from", "-", "--names-from", "MORE=private-sentinel")]
    [InlineData("--check", "--names-from")]
    [InlineData("--check", "--names-from", "-", "--man")]
    [InlineData("--check", "--names-from", "-", "--completion", "bash")]
    public void NamesFrom_UsageBeforeReadingPipe(params string[] options)
    {
        var result = RunHeld(5000, null, options);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdOut);
        Assert.NotEmpty(result.StdErr);
        Assert.DoesNotContain("private-sentinel", result.StdErr);
    }

    [Fact]
    public void NamesFrom_SanitizesBadLineAndBadPath()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad", "ENVX_CHECK\nKEY=private-sentinel\n");
        foreach (string[] options in new string[][] { [], ["-q"], ["-v"], ["--json"] })
        {
            var bad = Run(["--check", "--names-from", file, .. options]);
            Assert.Equal(3, bad.Exit);
            Assert.DoesNotContain("private-sentinel", bad.StdOut + bad.StdErr);
            Assert.DoesNotContain("ENVX_CHECK", bad.StdOut + bad.StdErr);
            var absent = RunIn(dir.Root, ["--check", "--names-from", "KEY=private-sentinel", .. options]);
            Assert.Equal(4, absent.Exit);
            Assert.DoesNotContain("private-sentinel", absent.StdOut + absent.StdErr);
        }
        Assert.Equal(4, Run("--check", "--names-from", dir.Root).Exit);
        File.WriteAllBytes(file, [65, 10, 0xE2, 0x82]);
        var broken = Run("--json", "--names-from", file, "--check");
        Assert.Equal(3, broken.Exit);
        Assert.Equal("invalid_encoding", Envelope(broken.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void NamesFrom_ByteItemAndLineBounds()
    {
        string exact = string.Concat(Enumerable.Repeat(new string('X', 32767) + "\n", 32));
        Assert.Equal(EnvNameList.MaxBytes, Encoding.UTF8.GetByteCount(exact));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(exact));
        Assert.Equal(32, EnvNameList.Parse(CommandRuntime.ReadNamesStream(stream)).Length);
        using var big = new MemoryStream(Encoding.UTF8.GetBytes("\ufeff" + exact));
        var limit = Assert.Throws<EnvxException>(() => CommandRuntime.ReadNamesStream(big));
        Assert.Equal("invalid_input", limit.Code);
        Assert.Equal(EnvNameList.MaxBytes + 1L, big.Position);
        string many = string.Concat(Enumerable.Repeat("X\n", EnvNameList.MaxItems));
        Assert.Equal(EnvNameList.MaxItems, EnvNameList.Parse(many).Length);
        Assert.Equal("invalid_input", Assert.Throws<EnvxException>(() => EnvNameList.Parse(many + "X")).Code);
        Assert.Equal("invalid_input", Assert.Throws<EnvxException>(() => EnvNameList.Parse(new string('x', 32768))).Code);
        using var dir = new TempDir();
        string tooLarge = dir.WriteFile("large", exact + "X");
        var failed = Run("--check", "--names-from", tooLarge, "--json");
        Assert.Equal(3, failed.Exit);
        Assert.Equal("invalid_input", Envelope(failed.StdOut).GetProperty("error").GetProperty("code").GetString());
    }
}
