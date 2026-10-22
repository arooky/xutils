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

    /// <summary>
    /// 子命令探测必须跳过前置选项，并跳过 --format / --section 的值。
    /// kvx 有带值选项，不能假定子命令是第二个词。
    /// </summary>
    [Fact]
    public void SubcommandDetection_SkipsLeadingOptionsAndValuedFlags()
    {
        Assert.Contains("for ((i = 1; i < COMP_CWORD; i++))", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("-*)   ;;", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("--format|--section", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("skip_next", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.DoesNotContain("COMP_WORDS[1]", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.DoesNotContain("compgen -f", CompletionScripts.Bash, StringComparison.Ordinal);

        Assert.Contains("for (( i = 2; i < CURRENT; i++ ))", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.Contains("--format|--section", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.Contains("skip_next", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.DoesNotContain("${words[2]}", CompletionScripts.Zsh, StringComparison.Ordinal);

        Assert.Contains("foreach ($token in $tokens)", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("if ($token.StartsWith('-')) { continue }", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("$skipNext", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("'--format'", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("'--section'", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.DoesNotContain("$prev", CompletionScripts.Pwsh, StringComparison.Ordinal);
    }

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
