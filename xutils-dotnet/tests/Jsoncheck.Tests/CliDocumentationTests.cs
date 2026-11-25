using System.CommandLine;
using System.Text.RegularExpressions;
using Jsoncheck;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void RootName_IsAlwaysAUserPath_AndResponseCyclesAreUsageErrors()
    {
        using var fixtures = new TempDir();
        string name = RootCommand.Build(out _).Name;
        fixtures.Write(name, "{}");
        fixtures.Write("other", "[]");
        Assert.Equal(0, RunInCwd(fixtures.Root, name, "other").Exit);
        Assert.Equal(2, RunInCwd(fixtures.Root, name, "-").Exit);
        Assert.Equal(2, RunInCwd(fixtures.Root, name, "--man").Exit);
        fixtures.Write("cycle.rsp", "@cycle.rsp");
        CliResult cycle = RunInCwd(fixtures.Root, "@cycle.rsp");
        Assert.Equal(2, cycle.Exit);
        Assert.Contains("循环引用", cycle.StdErr);
    }

    [Fact]
    public void ResponseFiles_PreserveQuotesBomComments_AndReadSharedInputOnce()
    {
        using var fixtures = new TempDir();
        string file = fixtures.Write("中文 空格.json", "{}");
        string inner = fixtures.Write("inner.rsp", $"\"{file}\"\n");
        string outer = fixtures.Write("outer.rsp", "");
        File.WriteAllText(outer, $"# 注释\n--json\n\"@{inner}\"\n\"@{inner}\"\n", System.Text.Encoding.Unicode);
        var root = RootCommand.Build(out _);
        var cache = new ResponseFileCache();
        var parsed = root.Parse([root.Name, "@" + outer], cache.Configuration);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, cache.FileReadCount);
        Assert.Equal(0, Run("@" + outer).Exit);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void Completion_ContainsActualOptionsAndSupportedValues(string shell)
    {
        CliResult r = Run("--completion", shell);
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.StartsWith("# jsoncheck", r.StdOut);
        foreach (Option option in RootCommand.Build(out _).Options)
            foreach (string name in option.Aliases.Prepend(option.Name).Where(name => Regex.IsMatch(name, "^-{1,2}[A-Za-z0-9]")))
                Assert.Contains(name, r.StdOut);
        foreach (string value in new[] { "object", "array", "string", "number", "boolean", "null", "jsonl" })
            Assert.Contains(value, r.StdOut);
    }

    [Theory]
    [InlineData("--completion")]
    [InlineData("--completion", "fish")]
    [InlineData("--man=false")]
    [InlineData("--man", "false")]
    [InlineData("--man", "--man")]
    [InlineData("--completion", "bash", "--man")]
    [InlineData("--completion", "bash", "--pretty")]
    [InlineData("--man", "--input-format", "jsonl")]
    [InlineData("--man", "未读取的文件")]
    public void Documentation_RejectsCombinationsWithoutReadingInput(params string[] args)
    {
        CliResult r = RunWithStdin("not json", args);
        Assert.Equal(2, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.NotEmpty(r.StdErr);
    }

    [Fact]
    public void Documentation_RejectsJsonWithExistingUsageCode()
    {
        CliResult r = RunWithStdin("not json", "--json", "--man");
        Assert.Equal(2, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Equal("usage", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("--expect-type", "true")]
    [InlineData("--get")]
    [InlineData("--unknown-option")]
    public void ParseError_WithJson_UsesExistingUsageReport(params string[] args)
    {
        CliResult r = RunWithStdin("not json", ["--json", .. args]);
        Assert.Equal(2, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Equal("usage", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Documentation_DoesNotStealOrdinaryOrDashFileNames()
    {
        using var fixtures = new TempDir();
        foreach (string name in new[] { "completion", "man", "--pretty", "@literal" })
            fixtures.Write(name, "{}");
        Assert.Equal(0, RunInCwd(fixtures.Root, "completion", "man").Exit);
        Assert.Equal(0, RunInCwd(fixtures.Root, "--", "--pretty").Exit);
        Assert.Equal(0, RunInCwd(fixtures.Root, "--", "@literal").Exit);
        Assert.Equal(2, Run("--not-an-option").Exit);
        Assert.Equal(2, RunInCwd(fixtures.Root, "--not-an-option", "--", "--pretty").Exit);
    }
}
