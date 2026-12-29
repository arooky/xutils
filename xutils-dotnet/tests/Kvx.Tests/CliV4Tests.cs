using Kvx;

namespace Kvx.Tests;

/// <summary>进程内 CLI 运行器。与 CliTests 同属 KvxConsole 集合，避免并行改写 Console。</summary>
internal static class KvxCli
{
    private static readonly Lock Gate = new();

    internal static CliResult Run(params string[] args) => RunWithStdin(null, args);

    internal static CliResult RunWithStdin(string? stdin, params string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }

                int exit = Program.Run(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
                Console.SetIn(oldIn);
            }
        }
    }
}

internal sealed record CliResult(int Exit, string StdOut, string StdErr);

/// <summary>completion 子命令的命令级测试（设计文档 §2.7）。</summary>
[Collection("KvxConsole")]
public class CompletionCliTests
{
    [Fact]
    public void Bash_OutputsTemplate()
    {
        CliResult r = KvxCli.Run("completion", "bash");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.For(CompletionScripts.ShellBash), r.StdOut);
        Assert.Equal("", r.StdErr);
        Assert.Contains("_kvx_complete", r.StdOut);
        Assert.Contains("complete -F", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
    }

    [Fact]
    public void Zsh_OutputsTemplate()
    {
        CliResult r = KvxCli.Run("completion", "zsh");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.For(CompletionScripts.ShellZsh), r.StdOut);
        Assert.Contains("compdef", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
    }

    [Fact]
    public void Pwsh_OutputsTemplate()
    {
        CliResult r = KvxCli.Run("completion", "pwsh");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.For(CompletionScripts.ShellPwsh), r.StdOut);
        Assert.Contains("Register-ArgumentCompleter", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
    }

    [Fact]
    public void MissingShell_UsageError()
    {
        CliResult r = KvxCli.Run("completion");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("cmd")]
    [InlineData("fish")]
    [InlineData("powershell")]
    public void UnsupportedShell_UsageError(string shell)
    {
        CliResult r = KvxCli.Run("completion", shell);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Theory]
    [InlineData("completion", "bash", "--json")]
    [InlineData("completion", "zsh", "--json")]
    [InlineData("completion", "pwsh", "--json")]
    [InlineData("--json", "completion", "bash")]
    public void JsonFlag_UsageError(params string[] args)
    {
        CliResult r = KvxCli.Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("completion: 不接受", r.StdErr);
    }

    [Theory]
    [InlineData("completion", "bash", "--format", "toml")]
    [InlineData("completion", "zsh", "--section", "database")]
    [InlineData("completion", "pwsh", "--reveal")]
    [InlineData("--format", "toml", "completion", "bash")]
    [InlineData("--reveal", "completion", "zsh")]
    [InlineData("completion", "bash", "--dry-run")]
    [InlineData("completion", "bash", "extra")]
    public void UnregisteredOptions_UsageError(params string[] args)
    {
        CliResult r = KvxCli.Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void QuietVerboseNoColor_SilentlyIgnored()
    {
        CliResult r = KvxCli.Run("completion", "bash", "-q", "-v", "--no-color");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.For(CompletionScripts.ShellBash), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void DoesNotReadStdin()
    {
        CliResult r = KvxCli.RunWithStdin("noise\n", "completion", "bash");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.For(CompletionScripts.ShellBash), r.StdOut);
    }

    [Fact]
    public void Help_ContainsExamples()
    {
        CliResult r = KvxCli.Run("completion", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx completion bash", r.StdOut);
        Assert.Contains("kvx completion pwsh", r.StdOut);
        Assert.Contains("用法:", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }

    [Fact]
    public void HelpExamples_AreRunnable()
    {
        Assert.Contains("kvx completion bash", CompletionCommand.Examples);
        Assert.Equal(ExitCodes.Ok, KvxCli.Run("completion", "bash").Exit);

        Assert.Contains("kvx completion pwsh", CompletionCommand.Examples);
        Assert.Equal(ExitCodes.Ok, KvxCli.Run("completion", "pwsh").Exit);
    }
}

/// <summary>man 子命令的命令级测试（设计文档 §2.7）。</summary>
[Collection("KvxConsole")]
public class ManCliTests
{
    [Fact]
    public void Man_WritesTemplateToStdout()
    {
        CliResult r = KvxCli.Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text, r.StdOut);
        Assert.Equal("", r.StdErr);
        Assert.DoesNotContain("\r", r.StdOut);
    }

    [Fact]
    public void Man_HasThHeader()
    {
        CliResult r = KvxCli.Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith(".TH KVX", r.StdOut);
        Assert.Contains("kvx 0.12.0", r.StdOut);
    }

    [Fact]
    public void Man_ExtraArgument_UsageError()
    {
        CliResult r = KvxCli.Run("man", "extra");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void Man_JsonFlag_UsageError()
    {
        CliResult r = KvxCli.Run("man", "--json");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("man: 不接受", r.StdErr);
    }

    [Theory]
    [InlineData("-q")]
    [InlineData("--quiet")]
    [InlineData("-v")]
    [InlineData("--verbose")]
    [InlineData("--no-color")]
    public void Man_SilentFlags_HaveNoEffect(string flag)
    {
        CliResult r = KvxCli.Run("man", flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text, r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Man_DoesNotReadStdin()
    {
        CliResult r = KvxCli.RunWithStdin("noise\n", "man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text, r.StdOut);
    }

    [Fact]
    public void ManHelp_ContainsExamples()
    {
        CliResult r = KvxCli.Run("man", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx man", r.StdOut);
        Assert.Contains("用法:", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }

    [Fact]
    public void HelpExamples_AreRunnable()
    {
        Assert.Contains("kvx man", ManCommand.Examples);
        CliResult r = KvxCli.Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith(".TH", r.StdOut);
        Assert.EndsWith("\n", r.StdOut);
        Assert.DoesNotContain("\r", r.StdOut);
    }
}

/// <summary>v0.4 命令面联动：根帮助与裸调用列出 completion / man。</summary>
[Collection("KvxConsole")]
public class RootHelpV4Tests
{
    [Fact]
    public void RootHelp_ListsCompletionAndManSubcommands()
    {
        CliResult r = KvxCli.Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("completion", r.StdOut);
        Assert.Contains("man", r.StdOut);
        Assert.Contains("kvx completion bash", r.StdOut);
        Assert.Contains("kvx man", r.StdOut);
    }

    [Fact]
    public void BareInvocation_ListsAllSubcommands()
    {
        CliResult r = KvxCli.Run();
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少子命令", r.StdErr);
        Assert.Contains("completion", r.StdErr);
        Assert.Contains("man", r.StdErr);
    }
}
