using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Pathx;

namespace Pathx.Tests;

/// <summary>
/// 命令面守护测试（设计文档 §2.4 completion 维护约定）：
/// 从 Program.BuildRootCommand() 遍历实际命令树的子命令名、选项名/别名与枚举值，
/// 逐一断言三份静态补全模板（bash / zsh / pwsh）包含之——命令面变更未同步模板时构建失败而非静默过期。
/// </summary>
public class CompletionGuardTests
{
    /// <summary>三份模板（断言目标）。</summary>
    private static readonly (string Shell, string Template)[] Templates =
    [
        ("bash", CompletionScripts.Bash),
        ("zsh", CompletionScripts.Zsh),
        ("pwsh", CompletionScripts.Pwsh),
    ];

    /// <summary>
    /// 参与守护的别名形态：-x / --xxx。排除 System.CommandLine 内置 HelpOption 的
    /// Windows 风格别名（/h、-?、/?），补全模板不承诺覆盖这些非常规形态。
    /// </summary>
    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    /// <summary>
    /// 子命令总数守护：v0.5 新增 join 后为 14（§2.7 命令面联动：13 → 14；v0.4 为 12 → 13）。
    /// </summary>
    [Fact]
    public void CommandSurface_HasFourteenSubcommands()
    {
        RootCommand root = Program.BuildRootCommand();
        Assert.Equal(14, root.Subcommands.Count);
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

    /// <summary>选项名与常规别名逐一出现在三份模板中。</summary>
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
    /// 前置全局选项探测守护（v0.3 评审修复）：三份模板的子命令探测必须遍历已输入词、
    /// 跳过 -* 开头的前置全局选项与 --as 的值 token，而非假定“子命令是第二个词”，
    /// 保证 `pathx --as unix normalize <Tab>` 等前置写法能补全子命令级选项。
    /// </summary>
    [Fact]
    public void SubcommandDetection_SkipsLeadingGlobalOptions()
    {
        // bash：遍历 COMP_WORDS 的探测循环 + --as 值 token 跳过，不再直读 COMP_WORDS[1]
        Assert.Contains("for ((i = 1; i < COMP_CWORD; i++))", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("skip_next", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.DoesNotContain("COMP_WORDS[1]", CompletionScripts.Bash, StringComparison.Ordinal);
        // zsh：遍历 words 的同型循环，不再直读 words[2]
        Assert.Contains("for (( i = 2; i < CURRENT; i++ ))", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.Contains("skip_next", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.DoesNotContain("${words[2]}", CompletionScripts.Zsh, StringComparison.Ordinal);
        // pwsh：按序扫描 token 的循环 + --as 值 token 跳过
        Assert.Contains("foreach ($token in $tokens)", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("$skipNext", CompletionScripts.Pwsh, StringComparison.Ordinal);
    }

    /// <summary>
    /// 枚举值守护：从实际命令树定位选项/参数符号，经 Symbol.GetCompletions 取补全候选，
    /// 断言候选与三份模板均覆盖全部枚举取值（--as / --to / --shell / completion 的 shell 参数）。
    /// </summary>
    [Theory]
    [InlineData("", "--as", new[] { "auto", "windows", "unix" })]
    [InlineData("convert", "--to", new[] { "windows", "unix", "wsl" })]
    [InlineData("quote", "--shell", new[] { "auto", "bash", "powershell", "cmd" })]
    [InlineData("completion", null, new[] { "bash", "zsh", "pwsh" })]
    public void EnumValues_PresentInCompletionsAndTemplates(
        string commandName, string? optionName, string[] expectedValues)
    {
        RootCommand root = Program.BuildRootCommand();
        // 空命令名 → 根级全局选项；optionName 为空 → 命令的首个位置参数（completion 的 shell）
        Command owner = commandName.Length == 0
            ? root
            : root.Subcommands.Single(c => c.Name == commandName);
        Symbol symbol = optionName is null
            ? owner.Arguments[0]
            : owner.Options.Single(o => o.Name == optionName);
        string[] labels = [.. symbol.GetCompletions(CompletionContext.Empty).Select(item => item.Label)];
        foreach (string value in expectedValues)
        {
            Assert.Contains(value, labels);
            foreach ((string shell, string template) in Templates)
            {
                Assert.True(template.Contains(value, StringComparison.Ordinal),
                    $"{shell} 模板缺少枚举值 '{value}'");
            }
        }
    }
}
