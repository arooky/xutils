using System.CommandLine;
using System.Text.RegularExpressions;

namespace Envx.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void CompletionMode_ProducesOfflineScriptAndKeepsSurfaceAligned(string shell)
    {
        CliResult r = Run("--completion", shell);
        Assert.Equal(0, r.Exit);
        Assert.Equal("", r.StdErr);
        Assert.StartsWith("# envx", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
        var root = Envx.RootCommand.Build(out _);
        foreach (Option option in root.Options)
        {
            foreach (string name in option.Aliases.Prepend(option.Name).Where(n => Regex.IsMatch(n, "^-{1,2}[A-Za-z0-9]")))
                Assert.Contains(name, r.StdOut);
        }
        foreach (string value in new[] { "process", "user", "machine", "bash", "zsh", "pwsh" }) Assert.Contains(value, r.StdOut);
    }

    [Theory]
    [InlineData("--completion")]
    [InlineData("--completion", "fish")]
    [InlineData("--completion", "bash", "--man")]
    [InlineData("--completion", "bash", "NAME")]
    [InlineData("--man", "--file", "-")]
    [InlineData("--man", "--target", "process")]
    [InlineData("--man", "--json")]
    [InlineData("--man", "--reveal")]
    [InlineData("--completion", "pwsh", "--split")]
    [InlineData("--man", "--man")]
    [InlineData("--man=false")]
    [InlineData("--man", "false")]
    [InlineData("--completion", "bash", "--man=false")]
    public void DocumentationMode_RejectsQueryCombinationsBeforeReadingInput(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(2, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEmpty(r.StdErr);
    }

    [Fact]
    public void CompletionAndMan_RemainOrdinaryVariableNames()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile(".env", "completion=补全名称\nman=手册名称\n--man=减号名称\n");
        foreach ((string name, string expected) in new[] { ("completion", "补全名称"), ("man", "手册名称"), ("--man", "减号名称") })
        {
            CliResult r = Run("--file", file, "-q", "--", name);
            Assert.Equal(0, r.Exit);
            Assert.Equal(expected + "\n", r.StdOut);
            Assert.Equal("", r.StdErr);
        }
    }

    [Fact]
    public void ManualAndCompletionExamples_ProduceSaveableArtifacts()
    {
        using var dir = new TempDir();
        CliResult completion = Run("--completion", "bash");
        string script = dir.WriteFile("envx-completion.bash", completion.StdOut);
        Assert.Contains("complete -o filenames -F _envx_complete envx", File.ReadAllText(script));
        CliResult manual = Run("--man");
        string path = dir.WriteFile("envx.1", manual.StdOut);
        Assert.StartsWith(".TH ENVX 1", File.ReadAllText(path));
        Assert.Contains(JsonOut.ToolVersion, manual.StdOut);
        string text = manual.StdOut.Replace("\\-", "-");
        foreach (Option option in Envx.RootCommand.Build(out _).Options) Assert.Contains(option.Name, text);
    }

    [Fact]
    public void ConfigurationRead_KeepsOpenedFileWhenItsNameBecomesDirectory()
    {
        using var dir = new TempDir();
        string path = dir.WriteFile("原配置.env", "FOO=最初的配置😀\n");
        using Stream input = CommandRuntime.OpenRegularReadStream(path);
        File.Move(path, path + ".moved");
        Directory.CreateDirectory(path);
        using var reader = new StreamReader(input, System.Text.Encoding.UTF8);
        Assert.Equal("FOO=最初的配置😀\n", reader.ReadToEnd());
        Assert.True(Directory.Exists(path));
    }
}
