using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Kvx;

namespace Kvx.Tests;

/// <summary>
/// 命令面守护测试（设计文档 §2.7）：遍历真实命令树，断言三份静态补全模板覆盖子命令、选项与枚举值。
/// </summary>
public class CompletionGuardTests
{
    private static readonly (string Shell, string Template)[] Templates =
    [
        ("bash", CompletionScripts.Bash),
        ("zsh", CompletionScripts.Zsh),
        ("pwsh", CompletionScripts.Pwsh),
    ];

    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    [Fact]
    public void CommandSurface_HasFiveSubcommands()
    {
        RootCommand root = Program.BuildRootCommand();
        Assert.Equal(5, root.Subcommands.Count);
    }

    [Fact]
    public void AllSubcommandNames_PresentInEveryTemplate()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Command command in root.Subcommands)
        {
            foreach ((string shell, string template) in Templates)
            {
                Assert.True(template.Contains(command.Name, StringComparison.Ordinal),
                    $"{shell} 模板缺少子命令 '{command.Name}'");
            }
        }
    }

    [Fact]
    public void GlobalOptionNamesAndAliases_PresentInEveryTemplate()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Option option in root.Options)
        {
            AssertOptionInTemplates(option, "全局");
        }
    }

    [Fact]
    public void CommandSpecificOptions_PresentInEveryTemplate()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Command command in root.Subcommands)
        {
            foreach (Option option in command.Options)
            {
                AssertOptionInTemplates(option, command.Name);
            }
        }
    }

    private static void AssertOptionInTemplates(Option option, string owner)
    {
        foreach (string name in EnumerateGuardedNames(option))
        {
            foreach ((string shell, string template) in Templates)
            {
                Assert.True(template.Contains(name, StringComparison.Ordinal),
                    $"{shell} 模板缺少 {owner} 选项 '{name}'");
            }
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

    // 实际命令/值/文件槽消费在completion_acceptance.py验证；不把模板变量名当用户契约。

    [Fact]
    public void CompletionShellEnumValues_PresentInCompletionsAndTemplates()
    {
        RootCommand root = Program.BuildRootCommand();
        Command completion = root.Subcommands.Single(c => c.Name == "completion");
        Symbol symbol = completion.Arguments[0];
        string[] labels = [.. symbol.GetCompletions(CompletionContext.Empty).Select(item => item.Label)];
        foreach (string value in new[] { "bash", "zsh", "pwsh" })
        {
            Assert.Contains(value, labels);
            foreach ((string shell, string template) in Templates)
            {
                Assert.True(template.Contains(value, StringComparison.Ordinal),
                    $"{shell} 模板缺少枚举值 '{value}'");
            }
        }
    }

    [Fact]
    public void CompletionScripts_UsesLfLineEndingsOnly()
    {
        foreach (string shell in new[] { CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh })
        {
            string script = CompletionScripts.For(shell);
            Assert.DoesNotContain("\r", script);
            Assert.EndsWith("\n", script);
        }
    }
}
