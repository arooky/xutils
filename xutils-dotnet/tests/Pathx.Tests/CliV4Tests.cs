using Pathx;

namespace Pathx.Tests;

/// <summary>
/// 全局 --read0 的命令级测试（设计文档 §2.6：stdin 批处理时以 NUL 为记录终止符；
/// 仅批处理合法，否则退出码 2；与 --json / -0 完全正交，唯一互斥仍是 -0 与 --json）。
/// </summary>
public class Read0CliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>NUL 是记录终止符：a\0b\0 → 两条记录，尾随 NUL 不产生幻影空记录（§2.6）。</summary>
    [Fact]
    public void TwoRecords_TrailingNulProducesNoPhantom()
    {
        CliResult r = Run("a/./b\0c//d\0", "normalize", "-", "--read0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\nc/d\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>流末尾无 NUL 的残片仍作一条记录（容错，与行协议末行无换行符同义，§2.6）。</summary>
    [Fact]
    public void TrailingFragmentWithoutNul_IsARecord()
    {
        CliResult r = Run("a/./b\0c//d", "normalize", "-", "--read0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\nc/d\n", r.StdOut);
    }

    /// <summary>
    /// 空记录（连续 NUL）对齐各命令既有空输入语义：invalid_path、贡献退出码 3、
    /// 错误写 stderr 并继续处理后续记录（§2.6）。
    /// </summary>
    [Fact]
    public void EmptyRecord_InvalidPathAndContinues()
    {
        CliResult r = Run("a\0\0b\0", "normalize", "-", "--read0");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a\nb\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    /// <summary>空记录的唯一例外 quote：空字符串是合法可引用值 → 空引号、退出码 0（§2.6/§2.3）。</summary>
    [Fact]
    public void EmptyRecord_QuoteOutputsEmptyQuotes()
    {
        CliResult r = Run("a\0\0", "quote", "-", "--read0", "--shell", "bash");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a\n''\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// NUL 模式不剥尾随 CR（记录内容原样，§2.6）。经 --json 断言：
    /// 人类轨的 \r 会被测试骨架的换行归一化吞掉，JSON 转义形态（\r）才可字节级断言。
    /// </summary>
    [Fact]
    public void Read0_DoesNotStripTrailingCr()
    {
        CliResult r = Run("a\r\0", "normalize", "-", "--read0", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"input\":\"a\\r\"", r.StdOut);
        Assert.Contains("\"normalized\":\"a\\r\"", r.StdOut);
    }

    /// <summary>对照：行协议下 ReadLine 仍剥 CRLF（v0.1 行为不变，§2.5）。</summary>
    [Fact]
    public void LineProtocol_StillStripsCr()
    {
        CliResult r = Run("a\r\n", "normalize", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"input\":\"a\"", r.StdOut);
        Assert.DoesNotContain("\\r", r.StdOut);
    }

    /// <summary>记录含 \n 时作为普通字符参与词法处理，不再切分记录（§2.6）。</summary>
    [Fact]
    public void RecordContainingNewline_IsOneRecord()
    {
        CliResult r = Run("a\nb\0", "normalize", "-", "--read0", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"input\":\"a\\nb\"", r.StdOut);
        // JSONL 恰好一行（末尾一个换行）
        Assert.Single(r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>空流（0 字节）→ 0 条记录，退出码 0（与行协议空 stdin 一致，§2.6）。</summary>
    [Fact]
    public void EmptyStream_ZeroRecordsExitZero()
    {
        CliResult r = Run("", "normalize", "-", "--read0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>--read0 -0：全 NUL 管道（推荐形态，§2.6 组合矩阵）。</summary>
    [Fact]
    public void Read0WithZero_FullNulPipeline()
    {
        CliResult r = Run("a/./b\0c//d\0", "normalize", "-", "--read0", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\0c/d\0", r.StdOut);
    }

    /// <summary>--read0 --json：NUL 读入 + JSONL 输出，合法组合（§2.6 组合矩阵）。</summary>
    [Fact]
    public void Read0WithJson_IsJsonLines()
    {
        CliResult r = Run("a/./b\0c//d\0", "normalize", "-", "--read0", "--json");
        Assert.Equal(0, r.Exit);
        string[] lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("{\"input\":\"a/./b\",\"normalized\":\"a/b\"}", lines[0]);
        Assert.Equal("{\"input\":\"c//d\",\"normalized\":\"c/d\"}", lines[1]);
    }

    /// <summary>--read0 单独使用：NUL 读入 + 换行输出（不报错，输出边界歧义由用户自担，§2.6）。</summary>
    [Fact]
    public void Read0Alone_HumanTrackUsesNewline()
    {
        CliResult r = Run("a/./b\0", "normalize", "-", "--read0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
    }

    /// <summary>-0 与 --json 的既有互斥不因 --read0 改变：三者并用 → 退出码 2（§2.1/§2.6）。</summary>
    [Theory]
    [InlineData("normalize", "-", "--read0", "-0", "--json")]
    [InlineData("normalize", "-", "--json", "--read0", "--zero")]
    public void Read0WithZeroAndJson_UsageError(params string[] args)
    {
        CliResult r = Run("a\0", args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    /// <summary>
    /// 非批处理调用传 --read0 → 退出码 2，不静默忽略（§2.6 裁决）：
    /// 支持批处理的命令在普通位置参数形态下同样拒绝。
    /// </summary>
    [Theory]
    [InlineData("normalize", "./a/../b")]
    [InlineData("absolute", "src")]
    [InlineData("split", "a/b.txt")]
    [InlineData("isabs", "/a")]
    [InlineData("convert", "C:\\a")]
    [InlineData("uri", "D:\\a")]
    [InlineData("quote", "a b")]
    [InlineData("basename", "a/b.txt")]
    public void NonBatchInvocation_Read0IsUsageError(string command, string path)
    {
        string[] args = command == "convert"
            ? [command, path, "--to", "unix", "--read0"]
            : [command, path, "--read0"];
        CliResult r = Run("", args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0 仅在 stdin 批处理", r.StdErr);
    }

    /// <summary>不支持 stdin 批处理的命令传 --read0 → 退出码 2（§2.6 适用矩阵）。</summary>
    [Theory]
    [InlineData("relative", "a", "b")]
    [InlineData("same", "/a", "/a")]
    [InlineData("completion", "bash")]
    [InlineData("man")]
    public void UnsupportedCommands_Read0IsUsageError(params string[] head)
    {
        CliResult r = Run("", [.. head, "--read0"]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0", r.StdErr);
    }

    /// <summary>裸调用（无子命令）传 --read0 同样是用法错误。</summary>
    [Fact]
    public void RootWithoutSubcommand_Read0IsUsageError()
    {
        CliResult r = Run("", "--read0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    /// <summary>
    /// 适用矩阵正向验证：13 个支持 stdin 读取的命令在 - 形态下均接受 --read0（§2.6 全量矩阵）。
    /// resolve 用 "." 保证物理存在；commonpath 的 stdin 是聚合一次（§2.9），故 stdin 给两条记录。
    /// </summary>
    [Theory]
    [InlineData("a/./b\0", new[] { "normalize", "-", "--read0" })]
    [InlineData("src\0", new[] { "absolute", "-", "--base", "D:\\p", "--read0" })]
    [InlineData("a/b.txt\0", new[] { "split", "-", "--read0" })]
    [InlineData("/a\0", new[] { "isabs", "-", "--read0" })]
    [InlineData(".\0", new[] { "resolve", "-", "--read0" })]
    [InlineData("C:\\Users\0", new[] { "convert", "-", "--to", "unix", "--read0" })]
    [InlineData("D:\\a\0", new[] { "uri", "-", "--read0" })]
    [InlineData("a b\0", new[] { "quote", "-", "--shell", "bash", "--read0" })]
    [InlineData("a/b.txt\0", new[] { "basename", "-", "--read0" })]
    [InlineData("a/b\0", new[] { "dirname", "-", "--read0" })]
    [InlineData("/usr/lib\0", new[] { "is-under", "-", "--base", "/usr", "--read0" })]
    [InlineData("a/b/c\0a/b/d\0", new[] { "commonpath", "-", "--read0" })]
    [InlineData("a/b.txt\0", new[] { "change-extension", "-", "--to", "md", "--read0" })]
    public void BatchCapableCommands_AcceptRead0(string stdin, string[] args)
    {
        CliResult r = Run(stdin, args);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.NotEqual("", r.StdOut);
    }

    /// <summary>--as 与 --read0 无交互：--as 管记录内容解释，--read0 管记录边界（§2.6）。</summary>
    [Fact]
    public void AsAndRead0_NoInteraction()
    {
        CliResult r = Run("C:/proj/./a/../b\0", "normalize", "-", "--read0", "--as", "windows");
        Assert.Equal(0, r.Exit);
        Assert.Equal("C:\\proj\\b\n", r.StdOut);
    }

    /// <summary>
    /// 示例即契约（conventions §6）：normalize --help 的全 NUL 管道示例可运行，
    /// basename --help 的 NUL 读入 + JSONL 示例可运行。
    /// </summary>
    [Fact]
    public void HelpExamples_Read0AreRunnable()
    {
        Assert.Contains("pathx normalize - --read0 -0", HelpText.NormalizeExamples);
        CliResult normalize = Run("./a/../b.cpp\0x/./y.cpp\0", "normalize", "-", "--read0", "-0");
        Assert.Equal(0, normalize.Exit);
        Assert.Equal("b.cpp\0x/y.cpp\0", normalize.StdOut);

        Assert.Contains("pathx basename - --read0 --json", HelpText.BasenameExamples);
        CliResult basename = Run("a/b.txt\0c/d.txt\0", "basename", "-", "--read0", "--json");
        Assert.Equal(0, basename.Exit);
        Assert.Equal(2, basename.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("\"basename\":\"b.txt\"", basename.StdOut);
    }
}

/// <summary>
/// man 子命令的命令级测试（设计文档 §2.6：输出内嵌 roff 模板到 stdout；
/// 多余参数或不适用选项 → 退出码 2；-q/-v/--no-color 静默无效果）。
/// </summary>
public class ManCliTests
{
    private static CliResult Run(params string[] args) => CliRunner.Run("", args);

    /// <summary>模板逐字节输出到 stdout（换行归一后与 ManPage.Text 一致）。</summary>
    [Fact]
    public void Man_WritesTemplateToStdout()
    {
        CliResult r = Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(ManPage.Text.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>.TH 首行与 lexgrog 可解析的 NAME 行形态（§2.6 语言裁决）。</summary>
    [Fact]
    public void Man_HasThHeaderAndLexgrogNameLine()
    {
        CliResult r = Run("man");
        Assert.StartsWith(".TH PATHX 1 ", r.StdOut);
        Assert.Contains(".SH NAME\npathx \\- 路径解释与转换工具\n", r.StdOut);
    }

    /// <summary>段序固定（§2.6 内容结构表）。</summary>
    [Fact]
    public void Man_SectionsInFixedOrder()
    {
        CliResult r = Run("man");
        string[] sections =
        [
            ".SH NAME", ".SH SYNOPSIS", ".SH DESCRIPTION", ".SH COMMANDS",
            ".SH OPTIONS", ".SH EXIT STATUS", ".SH EXAMPLES", ".SH SEE ALSO",
        ];
        int previous = -1;
        foreach (string section in sections)
        {
            int index = r.StdOut.IndexOf(section, StringComparison.Ordinal);
            Assert.True(index > previous, $"段 {section} 缺失或顺序错误");
            previous = index;
        }
    }

    /// <summary>多余参数 → 解析错误 → 退出码 2（§2.6 man 签名）。</summary>
    [Fact]
    public void Man_ExtraArgument_UsageError()
    {
        CliResult r = Run("man", "extra");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    /// <summary>输出是文档工件：--json / -0 / --as / --read0 一律退出码 2（§2.6 适用矩阵）。</summary>
    [Theory]
    [InlineData("--json")]
    [InlineData("-0")]
    [InlineData("--zero")]
    [InlineData("--read0")]
    public void Man_UnsupportedFlags_UsageError(string flag)
    {
        CliResult r = Run("man", flag);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Man_AsFlag_UsageError(string style)
    {
        // --as auto 与默认值相同，但显式传入仍是用法错误（显式性判定，§2.3）
        CliResult r = Run("man", "--as", style);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("不接受 --as", r.StdErr);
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

    /// <summary>man --help 带示例段与不适用提示（示例即契约，conventions §1.3/§6）。</summary>
    [Fact]
    public void ManHelp_HasExamplesAndUnsupportedNote()
    {
        CliResult r = Run("man", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx man > pathx.1", r.StdOut);
        Assert.Contains("pathx man | man -l -", r.StdOut);
        Assert.DoesNotContain("--json", r.StdOut);
        Assert.Contains("--help", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }

    /// <summary>示例即契约：`pathx man > pathx.1` 的输出即完整 roff 源（重定向内容非空且以 .TH 开头）。</summary>
    [Fact]
    public void HelpExample_ManRedirectProducesRoff()
    {
        Assert.Contains("pathx man > pathx.1", HelpText.ManExamples);
        CliResult r = Run("man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith(".TH", r.StdOut);
        Assert.EndsWith("\n", r.StdOut);
    }

    /// <summary>裸调用的子命令清单含 man（命令面联动，§2.6）。</summary>
    [Fact]
    public void RootWithoutSubcommand_ProvidesHelp()
    {
        CliResult r = CliRunner.Run("");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--help", r.StdErr);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    /// <summary>root 帮助保留手册与NUL输入入口，不堆叠通用错误表。</summary>
    [Fact]
    public void RootHelp_ShowsDocumentationAndInputOptions()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("查看完整手册", r.StdOut);
        Assert.Contains("--read0", r.StdOut);
        Assert.DoesNotContain("输入无效", r.StdOut);
    }
}
