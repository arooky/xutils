using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Linex;

namespace Linex.Tests;

/// <summary>补全模板与真实命令面一致（设计文档 §2.5）。</summary>
public class CompletionGuardTests
{
    private static readonly (string Shell, string Template)[] Templates =
    [
        ("bash", CompletionScripts.For("bash")),
        ("zsh", CompletionScripts.For("zsh")),
        ("pwsh", CompletionScripts.For("pwsh")),
    ];

    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    [Fact]
    public void CommandSurface_HasArtifactCommands()
    {
        System.CommandLine.RootCommand root = RootCommand.Build(out _);
        Assert.Equal(2, root.Subcommands.Count);
        Assert.Contains(root.Subcommands, command => command.Name == "completion");
        Assert.Contains(root.Subcommands, command => command.Name == "man");
    }

    [Fact]
    public void FlagsShellsAndCommands_PresentInEveryTemplate()
    {
        System.CommandLine.RootCommand root = RootCommand.Build(out _);
        foreach (Option option in root.Options)
        {
            foreach (string name in Names(option))
            {
                foreach ((string shell, string template) in Templates)
                {
                    Assert.True(template.Contains(name, StringComparison.Ordinal), $"{shell} 缺少 {name}");
                }
            }
        }

        foreach (string word in new[] { "completion", "man", "bash", "zsh", "pwsh", "--longer-than", "--extensions", "-e" })
        {
            foreach ((string shell, string template) in Templates)
            {
                Assert.Contains(word, template, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void ShellEnum_MatchesCommandTree()
    {
        System.CommandLine.RootCommand root = RootCommand.Build(out _);
        Command completion = root.Subcommands.Single(command => command.Name == "completion");
        string[] labels = [.. completion.Arguments[0].GetCompletions(CompletionContext.Empty).Select(item => item.Label)];
        Assert.Equal(["bash", "pwsh", "zsh"], labels.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Templates_UseLfAndDoNotInstallProfile()
    {
        foreach ((string _, string template) in Templates)
        {
            Assert.DoesNotContain("\r", template);
            Assert.DoesNotContain(">> ~/.bashrc", template, StringComparison.Ordinal);
            Assert.DoesNotContain(">> $PROFILE", template, StringComparison.Ordinal);
            Assert.EndsWith("\n", template);
        }

        Assert.Contains(".Replace(\"'\", \"''\")", CompletionScripts.For("pwsh"), StringComparison.Ordinal);
        Assert.DoesNotContain(@"[\s']", CompletionScripts.For("pwsh"), StringComparison.Ordinal);
        Assert.Contains("--longer-than|--extensions|-e)", CompletionScripts.For("bash"), StringComparison.Ordinal);
    }

    private static IEnumerable<string> Names(Option option)
    {
        if (GuardedAlias.IsMatch(option.Name))
        {
            yield return option.Name;
        }

        foreach (string alias in option.Aliases)
        {
            if (GuardedAlias.IsMatch(alias) && alias != option.Name)
            {
                yield return alias;
            }
        }
    }
}
