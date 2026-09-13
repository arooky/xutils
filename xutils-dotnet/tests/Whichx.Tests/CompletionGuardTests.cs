using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Whichx;

namespace Whichx.Tests;

/// <summary>
/// 命令面守护测试（设计文档 §2.6 completion 维护约定）：
/// 从 Program.BuildRootCommand()（无参重载注入 ToolEnvironment.Stub，不读真实进程环境）
/// 遍历实际命令树的子命令名、选项名/别名与枚举值，逐一断言三份静态补全模板
/// （bash / zsh / pwsh）包含之——命令面变更未同步模板时构建失败而非静默过期。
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
    /// 子命令总数守护：v0.4 为 4（resolve / path / completion / man）。
    /// 新增子命令时必须同步更新三份补全模板与本断言（§2.6 命令面联动）。
    /// </summary>
    [Fact]
    public void CommandSurface_HasFourSubcommands()
    {
        RootCommand root = Program.BuildRootCommand();
        Assert.Equal(4, root.Subcommands.Count);
    }

    /// <summary>每个子命令名逐一出现在三份模板中。</summary>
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

    /// <summary>全局选项名与常规别名逐一出现在三份模板中。</summary>
    [Fact]
    public void GlobalOptionNamesAndAliases_PresentInEveryTemplate()
    {
        RootCommand root = Program.BuildRootCommand();
        foreach (Option option in root.Options)
        {
            AssertOptionInTemplates(option, "全局");
        }
    }

    /// <summary>各子命令专属选项名与别名逐一出现在三份模板中。</summary>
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
    /// 前置全局选项探测守护：三份模板的子命令探测必须遍历已输入词、跳过 -* 开头的前置全局选项，
    /// 而非假定“子命令是第二个词”，保证 `whichx --json resolve <Tab>` 等前置写法能补全子命令级选项。
    /// whichx 全局选项均为布尔 flag（无带值全局选项），故 bash/zsh 无需 skip_next；
    /// pwsh 因 --env 为带值子命令选项，用 $skipNext 跳过其值 token。
    /// </summary>
    [Fact]
    public void SubcommandDetection_SkipsLeadingGlobalOptions()
    {
        // bash：遍历 COMP_WORDS 的探测循环 + 跳过 -* 词，不再直读 COMP_WORDS[1]
        Assert.Contains("for ((i = 1; i < COMP_CWORD; i++))", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("-*)   ;;", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.DoesNotContain("COMP_WORDS[1]", CompletionScripts.Bash, StringComparison.Ordinal);
        // zsh：遍历 words 的同型循环，不再直读 words[2]
        Assert.Contains("for (( i = 2; i < CURRENT; i++ ))", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.Contains("-*)   ;;", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.DoesNotContain("${words[2]}", CompletionScripts.Zsh, StringComparison.Ordinal);
        // pwsh：按序扫描 token 的循环 + 跳过 - 开头词 + --env 值 token 跳过
        Assert.Contains("foreach ($token in $tokens)", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("if ($token.StartsWith('-')) { continue }", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains("$skipNext", CompletionScripts.Pwsh, StringComparison.Ordinal);
    }

    /// <summary>
    /// 枚举值守护：从实际命令树定位 completion 的 shell 位置参数，经 Symbol.GetCompletions 取补全候选，
    /// 断言候选与三份模板均覆盖全部枚举取值（bash / zsh / pwsh）。
    /// </summary>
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

    /// <summary>
    /// 行尾守护：For(shell) 返回的三份脚本均固定 LF，不得携带 CR。
    /// 原始字符串字面量携带源文件行尾（本仓库为 CRLF），若不归一，
    /// Windows 上编译的 AOT 产物会输出 CRLF 的 bash/zsh 脚本，source 时产生 $'\r' 伪影。
    /// </summary>
    [Fact]
    public void CompletionScripts_UsesLfLineEndingsOnly()
    {
        foreach (string shell in new[] { CompletionScripts.ShellBash, CompletionScripts.ShellZsh, CompletionScripts.ShellPwsh })
        {
            string script = CompletionScripts.For(shell);
            Assert.DoesNotContain("\r", script);
        }
    }
}
