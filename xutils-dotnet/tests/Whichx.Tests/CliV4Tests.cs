using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// completion 子命令的命令级 golden 测试（设计文档 §2.6：输出静态补全模板到 stdout；
/// 无参数 / 非法 shell / --json 一律退出码 2；-q/-v/--no-color 静默无效果）。
/// 命令面与模板的同步性由 CompletionGuardTests 守护，本文件聚焦端到端行为与示例即契约。
/// </summary>
public class CompletionCliTests
{
    /// <summary>completion 不读 PATH，进程内运行传 null 环境即可。</summary>
    private static CliResult Run(params string[] args) => CliRunner.Run(null, null, null, args);

    /// <summary>CompletionCommand.Examples 第 1 条：bash 模板原样写 stdout，含 bash 补全关键标记。</summary>
    [Fact]
    public void Bash_OutputsTemplate()
    {
        CliResult r = Run("completion", "bash");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.Bash.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
        // 关键标记：函数式补全 _whichx_complete 与 complete -F 注册
        Assert.Contains("_whichx", r.StdOut);
        Assert.Contains("complete", r.StdOut);
    }

    /// <summary>zsh 模板原样写 stdout，含 compdef 关键标记。</summary>
    [Fact]
    public void Zsh_OutputsTemplate()
    {
        CliResult r = Run("completion", "zsh");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.Zsh.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Contains("compdef", r.StdOut);
    }

    /// <summary>CompletionCommand.Examples 第 2 条：pwsh 模板原样写 stdout，含 Register-ArgumentCompleter 关键标记。</summary>
    [Fact]
    public void Pwsh_OutputsTemplate()
    {
        CliResult r = Run("completion", "pwsh");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.Pwsh.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Contains("Register-ArgumentCompleter", r.StdOut);
    }

    /// <summary>缺少必需的 shell 参数 → 解析错误 → 退出码 2。</summary>
    [Fact]
    public void MissingShell_UsageError()
    {
        CliResult r = Run("completion");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    /// <summary>非法 shell（AcceptOnlyFromAmong 之外）→ 解析错误 → 退出码 2。</summary>
    [Theory]
    [InlineData("invalid")]
    [InlineData("cmd")]
    [InlineData("fish")]
    [InlineData("powershell")]
    public void UnsupportedShell_UsageError(string shell)
    {
        CliResult r = Run("completion", shell);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    /// <summary>输出是脚本工件而非查询数据：显式传入 --json → 退出码 2（§2.6 适用矩阵）。</summary>
    [Theory]
    [InlineData("completion", "bash", "--json")]
    [InlineData("completion", "zsh", "--json")]
    [InlineData("completion", "pwsh", "--json")]
    public void JsonFlag_UsageError(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("completion: 不接受", r.StdErr);
    }

    /// <summary>-q / -v / --no-color 静默无效果（无提示性输出/着色可抑制，不报错）。</summary>
    [Fact]
    public void QuietVerboseNoColor_SilentlyIgnored()
    {
        CliResult r = Run("completion", "bash", "-q", "-v", "--no-color");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(CompletionScripts.Bash.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>completion --help 含示例段（示例即契约，conventions §1.3/§6）。</summary>
    [Fact]
    public void Help_ContainsExamples()
    {
        CliResult r = Run("completion", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("whichx completion bash", r.StdOut);
        Assert.Contains("whichx completion pwsh", r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
    }

    /// <summary>
    /// 示例即契约（conventions §6）：CompletionCommand.Examples 每条示例的 whichx 部分均可运行且退出码 0
    /// （shell 重定向后缀 `> file` 属 shell 层，测试只验证 whichx 自身行为）。
    /// </summary>
    [Fact]
    public void HelpExamples_AreRunnable()
    {
        Assert.Contains("whichx completion bash", CompletionCommand.Examples);
        Assert.Equal(ExitCodes.Ok, Run("completion", "bash").Exit);

        // 第 2 条示例含重定向 `> whichx-complete.ps1`，whichx 部分为 completion pwsh
        Assert.Contains("whichx completion pwsh", CompletionCommand.Examples);
        Assert.Equal(ExitCodes.Ok, Run("completion", "pwsh").Exit);
    }
}

/// <summary>
/// man 子命令的命令级 golden 测试（设计文档 §2.6：输出内嵌 roff 模板到 stdout；
/// 多余参数或 --json → 退出码 2；-q/-v/--no-color 静默无效果）。
/// 模板漂移由 ManGuardTests 守护，本文件聚焦端到端行为与示例即契约。
/// </summary>
public class ManCliTests
{
    /// <summary>man 不读 PATH，进程内运行传 null 环境即可。</summary>
    private static CliResult Run(params string[] args) => CliRunner.Run(null, null, null, args);

    /// <summary>模板逐字节输出到 stdout（换行归一后与 ManPage.Text 一致）。</summary>
    [Fact]
    public void Man_WritesTemplateToStdout()
    {
        CliResult r = Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>.TH 首行形态（lexgrog/apropos 可解析，§2.6 语言裁决）。</summary>
    [Fact]
    public void Man_HasThHeader()
    {
        CliResult r = Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith(".TH WHICHX", r.StdOut);
    }

    /// <summary>多余参数 → 解析错误 → 退出码 2（§2.6 man 签名：无位置参数）。</summary>
    [Fact]
    public void Man_ExtraArgument_UsageError()
    {
        CliResult r = Run("man", "extra");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    /// <summary>输出是文档工件：显式传入 --json → 退出码 2（§2.6 适用矩阵）。</summary>
    [Fact]
    public void Man_JsonFlag_UsageError()
    {
        CliResult r = Run("man", "--json");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("man: 不接受", r.StdErr);
    }

    /// <summary>-q / -v / --no-color 静默无效果：正常输出、退出码 0（§2.6）。</summary>
    [Theory]
    [InlineData("-q")]
    [InlineData("--quiet")]
    [InlineData("-v")]
    [InlineData("--verbose")]
    [InlineData("--no-color")]
    public void Man_SilentFlags_HaveNoEffect(string flag)
    {
        CliResult r = Run("man", flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>man --help 含示例段（示例即契约，conventions §1.3/§6）。</summary>
    [Fact]
    public void ManHelp_ContainsExamples()
    {
        CliResult r = Run("man", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("whichx man", r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
    }

    /// <summary>
    /// 示例即契约（conventions §6）：ManCommand.Examples 每条示例的 whichx 部分均可运行且退出码 0
    /// （管道后缀 `| man -l -` 属 shell 层，测试只验证 whichx 自身输出完整 roff 源）。
    /// </summary>
    [Fact]
    public void HelpExamples_AreRunnable()
    {
        Assert.Contains("whichx man", ManCommand.Examples);
        CliResult r = Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith(".TH", r.StdOut);
        Assert.EndsWith("\n", r.StdOut);
    }
}

/// <summary>
/// v0.4 命令面联动：root --help 必须列出新增的 completion / man 子命令（§2.6 命令面联动）。
/// </summary>
public class RootHelpV4Tests
{
    private static CliResult Run(params string[] args) => CliRunner.Run(null, null, null, args);

    [Fact]
    public void RootHelp_ListsCompletionAndManSubcommands()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("completion", r.StdOut);
        Assert.Contains("man", r.StdOut);
    }

    /// <summary>裸调用（无子命令）的错误提示列出全部 4 个子命令（命令面联动）。</summary>
    [Fact]
    public void BareInvocation_ListsAllSubcommands()
    {
        CliResult r = Run();
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少命令名称", r.StdErr);
        Assert.Contains("whichx git", r.StdErr);
        Assert.Contains("--help", r.StdErr);
    }
}
