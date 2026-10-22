using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Kvx;

namespace Kvx.Tests;

/// <summary>
/// man 模板漂移守护（设计文档 §2.7）：遍历真实命令树，并核对版本、退出码与行尾。
/// </summary>
[Collection("KvxConsole")]
public class ManGuardTests
{
    private static readonly string Plain = ManPage.Text.Replace(@"\-", "-", StringComparison.Ordinal);

    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    private static CliResult Run(params string[] args) => KvxCli.Run(args);

    [Fact]
    public void AllSubcommandNames_PresentInManPage()
    {
        RootCommand root = Program.BuildRootCommand();
        Assert.Equal(5, root.Subcommands.Count);
        foreach (Command command in root.Subcommands)
        {
            Assert.True(Plain.Contains(command.Name, StringComparison.Ordinal),
                $"man 模板缺少子命令 '{command.Name}'");
            Assert.True(ManPage.Text.Contains($@"\fB{command.Name}\fR", StringComparison.Ordinal)
                    || ManPage.Text.Contains($@".B kvx {command.Name}", StringComparison.Ordinal),
                $"man 模板 COMMANDS/SYNOPSIS 段缺少 '{command.Name}' 条目");
        }
    }

    [Fact]
    public void GlobalOptionNamesAndAliases_PresentInManPage()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Option option in root.Options)
        {
            AssertOptionInManPage(option, "全局");
        }
    }

    [Fact]
    public void CommandSpecificOptions_PresentInManPage()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Command command in root.Subcommands)
        {
            foreach (Option option in command.Options)
            {
                AssertOptionInManPage(option, command.Name);
            }
        }
    }

    private static void AssertOptionInManPage(Option option, string owner)
    {
        foreach (string name in EnumerateGuardedNames(option))
        {
            Assert.True(Plain.Contains(name, StringComparison.Ordinal),
                $"man 模板缺少 {owner} 选项 '{name}'");
        }
    }

    private static IEnumerable<string> EnumerateGuardedNames(Option option)
    {
        if (GuardedAlias.IsMatch(option.Name))
        {
            yield return option.Name;
        }

        foreach (string alias in option.Aliases)
        {
            if (GuardedAlias.IsMatch(alias))
            {
                yield return alias;
            }
        }
    }

    [Fact]
    public void CompletionShellEnumValues_PresentInManPage()
    {
        RootCommand root = Program.BuildRootCommand();
        Command completion = root.Subcommands.Single(c => c.Name == "completion");
        Symbol symbol = completion.Arguments[0];
        string[] labels = [.. symbol.GetCompletions(CompletionContext.Empty).Select(item => item.Label)];
        foreach (string value in new[] { "bash", "zsh", "pwsh" })
        {
            Assert.Contains(value, labels);
            Assert.True(Plain.Contains(value, StringComparison.Ordinal), $"man 模板缺少枚举值 '{value}'");
        }
    }

    [Fact]
    public void ThLine_VersionIsSameSourceAsToolVersion()
    {
        string first = ManPage.Text.Split('\n')[0];
        Assert.StartsWith(".TH KVX 1 ", first);
        Assert.Contains($"\"kvx {JsonOut.ToolVersion}\"", first);
        Assert.Contains("\"xutils\"", first);
    }

    [Fact]
    public void ThLine_VersionMatchesVersionOption()
    {
        CliResult version = Run("--version");
        Assert.Equal(ExitCodes.Ok, version.Exit);
        string versionLine = version.StdOut.TrimEnd('\n');
        Assert.Contains($"\"{versionLine}\"", ManPage.Text.Split('\n')[0]);
    }

    [Fact]
    public void ExitStatusSection_ListsAllExitCodes()
    {
        int start = ManPage.Text.IndexOf(".SH EXIT STATUS", StringComparison.Ordinal);
        int end = ManPage.Text.IndexOf(".SH EXAMPLES", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "man 模板缺少 EXIT STATUS 段");
        string section = ManPage.Text[start..end];
        foreach (string code in new[] { "0", "1", "2", "3", "4", "5", "124" })
        {
            Assert.True(section.Contains($".B {code}\n", StringComparison.Ordinal),
                $"EXIT STATUS 段缺少退出码 {code}");
        }

        Assert.Contains(@".B 10\-63", section, StringComparison.Ordinal);
    }

    [Fact]
    public void ExitCodesConstants_CoveredByExitStatusSection()
    {
        int start = ManPage.Text.IndexOf(".SH EXIT STATUS", StringComparison.Ordinal);
        int end = ManPage.Text.IndexOf(".SH EXAMPLES", StringComparison.Ordinal);
        string section = ManPage.Text[start..end];
        int[] codes =
        [
            ExitCodes.Ok, ExitCodes.ResultNo, ExitCodes.Usage,
            ExitCodes.InvalidInput, ExitCodes.NotFound, ExitCodes.PermissionDenied, ExitCodes.Timeout,
        ];
        foreach (int code in codes)
        {
            Assert.True(section.Contains($".B {code}\n", StringComparison.Ordinal),
                $"EXIT STATUS 段缺少 ExitCodes 常量 {code}");
        }
    }

    [Fact]
    public void ExamplesSection_IsNotEmpty()
    {
        int start = ManPage.Text.IndexOf(".SH EXAMPLES", StringComparison.Ordinal);
        int end = ManPage.Text.IndexOf(".SH SEE ALSO", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "man 模板缺少 EXAMPLES 段");
        string section = ManPage.Text[start..end];
        string[] exampleLines = section.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("kvx ", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(exampleLines);
    }

    [Fact]
    public void ManExitCodes_AreOnlyZeroAndTwo()
    {
        string[][] okInvocations =
        [
            ["man"], ["man", "-q"], ["man", "-v"], ["man", "--no-color"],
        ];
        foreach (string[] args in okInvocations)
        {
            Assert.Equal(ExitCodes.Ok, Run(args).Exit);
        }

        string[][] usageInvocations =
        [
            ["man", "extra"], ["man", "--json"], ["man", "--format", "toml"],
            ["man", "--reveal"], ["man", "--section", "database"],
            ["--format", "toml", "man"], ["--reveal", "man"],
        ];
        foreach (string[] args in usageInvocations)
        {
            CliResult result = Run(args);
            Assert.Equal(ExitCodes.Usage, result.Exit);
            Assert.Equal("", result.StdOut);
        }
    }

    [Fact]
    public void ManPage_UsesLfLineEndingsOnly()
    {
        Assert.DoesNotContain('\r', ManPage.Text);
        Assert.EndsWith("\n", ManPage.Text);
    }

    [Fact]
    public void ManPage_UsesEscapedHyphensForOptions()
    {
        foreach (string line in ManPage.Text.Split('\n'))
        {
            string withoutEscapes = line.Replace(@"\-", "\u0001", StringComparison.Ordinal);
            Assert.False(withoutEscapes.Contains("--", StringComparison.Ordinal),
                $"man 模板存在未转义的连字符：{line}");
        }
    }
}
