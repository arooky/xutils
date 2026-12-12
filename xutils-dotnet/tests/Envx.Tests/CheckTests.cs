using System.Text.Json;

namespace Envx.Tests;

public partial class CliTests
{
    [Fact]
    public void Check_HelpExamples_RealProcessAndFile()
    {
        var help = Run("--help");
        Assert.Contains("envx --check PATH ENVX_DEMO", help.StdOut);
        Assert.Contains("envx --check --non-empty --file .env FOO EMPTY", help.StdOut);
        var process = RunPipe([], "--check", "PATH", "ENVX_DEMO");
        Assert.Equal(1, process.Exit);
        Assert.Equal("non_empty\tPATH\nmissing\tENVX_DEMO\n", process.StdOut);
        Assert.Empty(process.StdErr);

        using var dir = new TempDir();
        string file = dir.WriteFile(".env", "FOO=合成值\nEMPTY=\n");
        var config = RunIn(Path.GetDirectoryName(file)!, "--check", "--non-empty", "--file", ".env", "FOO", "EMPTY");
        Assert.Equal(1, config.Exit);
        Assert.Equal("non_empty\tFOO\nempty\tEMPTY\n", config.StdOut);
        Assert.Empty(config.StdErr);
    }

    [Fact]
    public void Check_ProcessTarget_EmptyIsPresent_CaseAndQuiet()
    {
        using var present = new EnvVar(UniqueName(), "synthetic-only");
        using var empty = new EnvVar(UniqueName(), "", empty: true);
        string lower = present.Name.ToLowerInvariant();
        var actual = Run("--target", "process", "--check", present.Name, lower, empty.Name);
        string state = OperatingSystem.IsWindows() ? "non_empty" : "missing";
        Assert.Equal(OperatingSystem.IsWindows() ? 0 : 1, actual.Exit);
        Assert.Equal($"non_empty\t{present.Name}\n{state}\t{lower}\nempty\t{empty.Name}\n", actual.StdOut);
        Assert.Empty(actual.StdErr);
        var quiet = Run("--check", "-q", "-v", present.Name, empty.Name);
        Assert.Equal(0, quiet.Exit);
        Assert.Empty(quiet.StdOut);
        var strict = Run("--check", "--non-empty", "-q", "-v", empty.Name, present.Name, empty.Name);
        Assert.Equal(1, strict.Exit);
        Assert.Equal($"{empty.Name}\n{empty.Name}\n", strict.StdOut);
        var verbose = Run("--check", "-v", present.Name);
        Assert.Equal($"non_empty\t{present.Name}\nsource\tprocess\n", verbose.StdOut);
        var json = Run("--check", "--json", "-q", "-v", present.Name, empty.Name);
        Assert.Equal(0, json.Exit);
        var env = Envelope(json.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        Assert.False(env.GetProperty("result").GetProperty("non_empty").GetBoolean());
        Assert.True(env.GetProperty("result").GetProperty("checks")[1].GetProperty("passed").GetBoolean());
        Assert.DoesNotContain("synthetic-only", json.StdOut + json.StdErr);
    }

    [Fact]
    public void Check_Stdin_OnlyStatusAndNames_PreserveOrderAndDuplicates()
    {
        var bytes = "FOO=synthetic-only\r\nfoo=旧值\r\nfoo=\nWS= \n"u8.ToArray();
        var result = RunPipe(bytes, "--check", "--non-empty", "--file", "-", "--json", "foo", "FOO", "Missing", "WS", "foo");
        Assert.Equal(1, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.DoesNotContain("synthetic-only", result.StdOut);
        var envelope = Envelope(result.StdOut);
        Assert.False(envelope.GetProperty("ok").GetBoolean());
        Assert.Equal("check_failed", envelope.GetProperty("error").GetProperty("code").GetString());
        var report = envelope.GetProperty("result");
        Assert.Equal("file", report.GetProperty("target").GetString());
        Assert.Equal("-", report.GetProperty("file").GetString());
        Assert.True(report.GetProperty("non_empty").GetBoolean());
        Assert.Equal(4, report.EnumerateObject().Count());
        var items = report.GetProperty("checks").EnumerateArray().ToArray();
        Assert.Equal(new[] { "foo", "FOO", "Missing", "WS", "foo" }, items.Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(new[] { "empty", "non_empty", "missing", "non_empty", "empty" }, items.Select(x => x.GetProperty("state").GetString()));
        Assert.Equal(new[] { false, true, false, true, false }, items.Select(x => x.GetProperty("passed").GetBoolean()));
        Assert.All(items, item => Assert.Equal(3, item.EnumerateObject().Count()));
    }

    [Fact]
    public void Check_File_ExplicitLiteralNames_AndOldQueryMode()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile(".env", "--check=字面量\n--non-empty=另一个值\nfalse=合成\ntrue=合成\n");
        Assert.Equal("字面量\n", Run("--file", file, "-q", "--", "--check").StdOut);
        var result = Run("--file", file, "--check", "--", "--check", "--non-empty", "a\\b\tc\nd");
        Assert.Equal(1, result.Exit);
        Assert.Equal("non_empty\t--check\nnon_empty\t--non-empty\nmissing\ta\\\\b\\tc\\nd\n", result.StdOut);
        Assert.Equal(0, Run("--file", file, "--check", "false", "true").Exit);
        Assert.Equal(2, Run("--file", file, "foo", "bar").Exit);
        Assert.Equal(2, Run("--man", "--check").Exit);
        Assert.Equal(2, Run("--completion", "bash", "--non-empty").Exit);
    }

    [Fact]
    public void Check_RejectAttachedValuesAndEarlyUnknownOptions_KeepLiteralNames()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile(".env", "false=合成值\n--check=合成值\n--bogus=合成值\n");
        foreach (string option in new[] { "--check=false", "--check:true", "--non-empty=false", "--non-empty:true" })
        {
            var bad = Run("--file", file, "--check", option, "false");
            Assert.Equal(2, bad.Exit);
            Assert.Empty(bad.StdOut);
            Assert.DoesNotContain("合成值", bad.StdErr);
        }
        Assert.Equal(2, Run("--file", file, "--check", "--bogus", "--", "false").Exit);
        Assert.Equal(2, Run("--file", file, "--check", "--split=false", "false").Exit);
        Assert.Equal(0, Run("--file", file, "--check", "false", "--", "--check", "--bogus").Exit);
        Assert.Equal(3, Run("--file", file, "--check", "--", "--check=false").Exit);
    }

    [Theory]
    [InlineData(2, "--check")]
    [InlineData(2, "--check", "--split", "FOO")]
    [InlineData(2, "--non-empty", "FOO")]
    [InlineData(2, "--check", "--target", "process", "FOO")]
    [InlineData(3, "--check", "FOO", "-")]
    [InlineData(3, "--check", "FOO", "KEY=synthetic-invalid")]
    [InlineData(3, "--check", "FOO", " ")]
    public void Check_ValidateAllBeforeReadingOpenPipe(int code, params string[] args)
    {
        var result = RunHeld(5000, null, ["--json", "--file", "-", .. args]);
        Assert.Equal(code, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.DoesNotContain("synthetic-invalid", result.StdOut);
        var body = Envelope(result.StdOut);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("result").ValueKind);
        Assert.Equal(code == 2 ? "usage" : "invalid_name", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Check_BadSource_NeverEmitsPartialCheck()
    {
        var bad = RunPipe("FOO=synthetic-only\nbroken\n"u8.ToArray(), "--check", "--file", "-", "--json", "FOO", "BAR");
        Assert.Equal(3, bad.Exit);
        Assert.DoesNotContain("synthetic-only", bad.StdOut + bad.StdErr);
        Assert.Equal(JsonValueKind.Null, Envelope(bad.StdOut).GetProperty("result").ValueKind);
        var missing = Run("--check", "--json", "--file", UniqueName(), "A", "B");
        Assert.Equal(4, missing.Exit);
        Assert.Equal("not_found", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
    }
}
