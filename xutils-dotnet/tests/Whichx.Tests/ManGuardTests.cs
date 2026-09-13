using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.RegularExpressions;
using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// man 模板漂移守护测试（设计文档 §2.6 man 漂移守护，对齐 CompletionGuardTests 思路）：
/// 从 Program.BuildRootCommand()（无参重载注入 ToolEnvironment.Stub，不读真实进程环境）
/// 遍历实际命令树的子命令名、选项名/别名与枚举值，逐一断言内嵌 roff 模板包含之；
/// 另断言 .TH 版本串与 --version 同源、EXIT STATUS 段含全部退出码、行尾固定 LF、连字符转义。
/// 命令面变更未同步模板时构建失败而非静默过期。
/// </summary>
public class ManGuardTests
{
    /// <summary>
    /// 断言目标：roff 源中选项写作 `\-\-json` 形态（`\-` 是字面连字符转义），
    /// 反转义后再做 Ordinal 包含断言，避免每条断言重复写转义形态。
    /// </summary>
    private static readonly string Plain = ManPage.Text.Replace(@"\-", "-", StringComparison.Ordinal);

    /// <summary>参与守护的别名形态：-x / --xxx（与 CompletionGuardTests 同一口径）。</summary>
    private static readonly Regex GuardedAlias = new("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.Compiled);

    /// <summary>man/completion 不读 PATH，进程内运行传 null 环境即可。</summary>
    private static CliResult Run(params string[] args) => CliRunner.Run(null, null, null, args);

    [Fact]
    public void AllSubcommandNames_PresentInManPage()
    {
        RootCommand root = Program.BuildRootCommand();
        Assert.Equal(4, root.Subcommands.Count); // 命令面规模守护（§2.6：v0.4 = 4）
        foreach (Command command in root.Subcommands)
        {
            Assert.True(Plain.Contains(command.Name, StringComparison.Ordinal),
                $"man 模板缺少子命令 '{command.Name}'");
            // 每个子命令在 COMMANDS 段有独立条目（.TP 后的 \fB<name>\fR），或在 SYNOPSIS 段以 .B whichx <name> 出现
            Assert.True(ManPage.Text.Contains($@"\fB{command.Name}\fR", StringComparison.Ordinal)
                    || ManPage.Text.Contains($@".B whichx {command.Name}", StringComparison.Ordinal),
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

    /// <summary>枚举值守护：completion 的 shell 候选取自实际命令树的补全项，逐一断言 man 模板包含。</summary>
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

    /// <summary>.TH 版本串与 JsonOut.ToolVersion 同源（拼接而非硬编码，§2.6）。</summary>
    [Fact]
    public void ThLine_VersionIsSameSourceAsToolVersion()
    {
        string first = ManPage.Text.Split('\n')[0];
        Assert.StartsWith(".TH WHICHX 1 ", first);
        Assert.Contains($"\"whichx {JsonOut.ToolVersion}\"", first);
        Assert.Contains("\"xutils\"", first);
    }

    /// <summary>.TH 版本串与 whichx --version 实际输出一致（同源的端到端断言，§2.6）。</summary>
    [Fact]
    public void ThLine_VersionMatchesVersionOption()
    {
        CliResult version = Run("--version");
        Assert.Equal(ExitCodes.Ok, version.Exit);
        string versionLine = version.StdOut.TrimEnd('\n');
        Assert.Contains($"\"{versionLine}\"", ManPage.Text.Split('\n')[0]);
    }

    /// <summary>EXIT STATUS 段含全部退出码 0/1/2/3/4/5/10-63/124（§3 全量，§2.6 守护要求）。</summary>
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
        // 10-63 工具自定义区间（roff 中写作 .B 10\-63，连字符需转义）
        Assert.True(section.Contains(@".B 10\-63", StringComparison.Ordinal),
            "EXIT STATUS 段缺少退出码区间 10-63");
    }

    /// <summary>ExitCodes 常量与 EXIT STATUS 段逐一对应（新增退出码常量必须同步文档）。</summary>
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

    /// <summary>EXAMPLES 段非空（§2.6 内容结构：手册页必须给出可运行示例）。</summary>
    [Fact]
    public void ExamplesSection_IsNotEmpty()
    {
        int start = ManPage.Text.IndexOf(".SH EXAMPLES", StringComparison.Ordinal);
        int end = ManPage.Text.IndexOf(".SH SEE ALSO", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "man 模板缺少 EXAMPLES 段");
        string section = ManPage.Text[start..end];
        // 去掉段标题与 .nf/.fi 包裹后仍有实质示例行（以 whichx 开头）
        string[] exampleLines = section.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("whichx ", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(exampleLines);
    }

    /// <summary>
    /// man 的退出码全量断言（§2.6：仅 0 与 2，无 1/3/4/5 场景）：
    /// 成功形态一律 0，多余参数与不适用选项一律 2。
    /// </summary>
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
            ["man", "extra"], ["man", "--json"],
        ];
        foreach (string[] args in usageInvocations)
        {
            Assert.Equal(ExitCodes.Usage, Run(args).Exit);
        }
    }

    /// <summary>
    /// roff 源行尾固定 LF：模板不得随源文件行尾漂移（CR 在 man-db/groff 下产生 ^M 伪影）。
    /// </summary>
    [Fact]
    public void ManPage_UsesLfLineEndingsOnly()
    {
        Assert.DoesNotContain('\r', ManPage.Text);
        Assert.EndsWith("\n", ManPage.Text);
    }

    /// <summary>
    /// 内容结构守护：模板不得出现未反转义的裸 `--`（roff 中连字符须写 `\-`），
    /// 保证 groff 渲染不把 ASCII 连字符替换为连字号（man 页排版惯例）。
    /// </summary>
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
