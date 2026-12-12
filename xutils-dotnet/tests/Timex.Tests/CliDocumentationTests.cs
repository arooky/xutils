using System.CommandLine;
using System.Text.RegularExpressions;
using Timex;

namespace Timex.Tests;

public partial class CliTests
{
    [Fact]
    public void Help_ExplainsExplicitBoundaryAndRetainedImplicitAmbiguity()
    {
        CliResult r = Run("-h");
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Contains("计时选项放前，用 -- 隔离被测参数", r.StdOut);
        Assert.Contains("同名选项可能同时影响计时与子命令", r.StdOut);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void CompletionMode_ProducesOfflineScriptAndKeepsSurfaceAligned(string shell)
    {
        CliResult r = Run("--completion", shell);
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.StartsWith("# timex", r.StdOut);
        var root = RootCommand.Build([], [], new ResponseFileCache(), out _);
        foreach (Option option in root.Options)
            foreach (string name in option.Aliases.Prepend(option.Name).Where(name => Regex.IsMatch(name, "^-{1,2}[A-Za-z0-9]")))
                Assert.Contains(name, r.StdOut);
        foreach (string value in new[] { "bash", "zsh", "pwsh" }) Assert.Contains(value, r.StdOut);
    }

    [Theory]
    [InlineData("--completion")]
    [InlineData("--completion", "fish")]
    [InlineData("--completion", "bash", "--man")]
    [InlineData("--completion", "bash", "--runs", "2")]
    [InlineData("--man", "--warmup", "1")]
    [InlineData("--man", "--resources")]
    [InlineData("--man", "--child-output-dir", ".")]
    [InlineData("--completion", "bash", "--discard-child-output")]
    [InlineData("--man", "--", "未执行的命令")]
    [InlineData("--man", "ordinary-command")]
    [InlineData("--man", "--man")]
    [InlineData("--man=false")]
    [InlineData("--man", "false")]
    public void DocumentationMode_RejectsInvalidCombinations(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(2, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.NotEmpty(r.StdErr);
    }

    [Fact]
    public void DocumentationMode_InvalidCombinationWithJsonKeepsErrorContract()
    {
        CliResult r = Run("--json", "--man");
        Assert.Equal(2, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Equal("usage_error", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Manual_HasCurrentVersionAndAllActualOptions()
    {
        CliResult r = Run("--man");
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.StartsWith(".TH TIMEX 1", r.StdOut);
        Assert.Contains(JsonOut.ToolVersion, r.StdOut);
        string unescaped = r.StdOut.Replace("\\-", "-");
        foreach (Option option in RootCommand.Build([], [], new ResponseFileCache(), out _).Options)
            Assert.Contains(option.Name, unescaped);
        foreach (string code in new[] { "0", "1", "2", "3", "4", "5", "10-63", "124" })
            Assert.Contains(".B " + code + "\n", unescaped.Replace("\r\n", "\n"));
    }
}
