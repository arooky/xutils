using Pathx;

namespace Pathx.Tests;

/// <summary>
/// dirname 的命令级测试（设计文档 §2.8，v0.6）：--help 示例即契约（conventions §6），
/// 逐条配人类轨 + --json 轨 golden；另覆盖退出码边界（空路径 → 3、--as 非法值 / --read0 非批处理 → 2）、
/// -0 的 NUL 结尾、stdin 批处理人类轨与 JSONL 轨。
/// JSON golden 断言完整单行 envelope；version 沿用当前 ToolVersion（版本号提升是独立任务，§10 兼容性红线）。
/// </summary>
public class DirnameCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>当前 envelope 的 version 字段（与 JsonOut.ToolVersion 同源）。</summary>
    private const string Version = JsonOut.ToolVersion;

    /// <summary>拼一条完整单行 envelope 的 golden（成功轨）。</summary>
    private static string OkEnvelope(string resultJson)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"dirname","ok":true,"result":{{{resultJson}}},"error":null}""" + "\n";

    /// <summary>拼一条完整单行 envelope 的 golden（失败轨）。</summary>
    private static string ErrEnvelope(string code, string message)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"dirname","ok":false,"result":null,"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""" + "\n";

    // ---- --help 示例逐条对应测试 ----

    /// <summary>示例 1：pathx dirname a/b/c.txt → a/b</summary>
    [Fact]
    public void Example1_RelativeMultiComponent()
    {
        CliResult r = Run(null, "dirname", "a/b/c.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>示例 2：pathx dirname /foo/bar/ → /foo（尾部分隔符先去除再取父目录）</summary>
    [Fact]
    public void Example2_TrailingSeparatorStripped()
    {
        CliResult r = Run(null, "dirname", "/foo/bar/");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/foo\n", r.StdOut);
    }

    /// <summary>示例 3：pathx dirname file.txt → .（无目录部分）</summary>
    [Fact]
    public void Example3_NoDirectoryPart()
    {
        CliResult r = Run(null, "dirname", "file.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
    }

    /// <summary>示例 4：stdin 批处理</summary>
    [Fact]
    public void Example4_StdinBatch()
    {
        CliResult r = Run("a/b\nc/d\n", "dirname", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a\nc\n", r.StdOut);
    }

    // ---- JSON golden 测试 ----

    [Fact]
    public void Json_SimpleRelative()
    {
        CliResult r = Run(null, "dirname", "a/b/c.txt", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"a/b/c.txt","dirname":"a/b"}"""), r.StdOut);
    }

    [Fact]
    public void Json_AbsoluteUnix()
    {
        CliResult r = Run(null, "dirname", "/foo/bar/", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"/foo/bar/","dirname":"/foo"}"""), r.StdOut);
    }

    [Fact]
    public void Json_NoDirectoryPart()
    {
        CliResult r = Run(null, "dirname", "file.txt", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"file.txt","dirname":"."}"""), r.StdOut);
    }

    // ---- 边界用例（§2.8） ----

    /// <summary>纯根 / → /</summary>
    [Fact]
    public void Boundary_RootUnix()
    {
        CliResult r = Run(null, "dirname", "/");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/\n", r.StdOut);
    }

    /// <summary>盘符根 C:\ → C:\</summary>
    [Fact]
    public void Boundary_DriveRoot()
    {
        CliResult r = Run(null, "dirname", @"C:\");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("C:\\\n", r.StdOut);
    }

    /// <summary>UNC 路径 \\server\share\dir\file → \\server\share\dir</summary>
    [Fact]
    public void Boundary_UncWithDir()
    {
        CliResult r = Run(null, "dirname", @"\\server\share\dir\file");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("\\\\server\\share\\dir\n", r.StdOut);
    }

    /// <summary>UNC 根 \\server\share → \\server\share（不可再上溯）</summary>
    [Fact]
    public void Boundary_UncRoot()
    {
        CliResult r = Run(null, "dirname", @"\\server\share");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("\\\\server\\share\n", r.StdOut);
    }

    /// <summary>UNC 根下单组件 \\server\share\file → \\server\share（回到 UNC 根，人类轨）</summary>
    [Fact]
    public void Boundary_UncSingleComponent()
    {
        CliResult r = Run(null, "dirname", @"\\server\share\file");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("\\\\server\\share\n", r.StdOut);
    }

    /// <summary>UNC 根下单组件 JSON 轨：input/dirname 的反斜杠按 JSON 转义</summary>
    [Fact]
    public void Boundary_UncSingleComponent_JsonGolden()
    {
        CliResult r = Run(null, "dirname", @"\\server\share\file", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"\\\\server\\share\\file","dirname":"\\\\server\\share"}"""), r.StdOut);
    }

    /// <summary>"." → "."（折叠后无组件）</summary>
    [Fact]
    public void Boundary_Dot()
    {
        CliResult r = Run(null, "dirname", ".");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
    }

    /// <summary>".." → "."（前导 .. 作为唯一组件，parent 为空 → "."）</summary>
    [Fact]
    public void Boundary_DotDot()
    {
        CliResult r = Run(null, "dirname", "..");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
    }

    /// <summary>a/b/.. → "."（折叠后为单组件 a，无目录部分）</summary>
    [Fact]
    public void Boundary_DotDotFolding()
    {
        CliResult r = Run(null, "dirname", "a/b/..");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
    }

    /// <summary>--as unix 下反斜杠路径为单一组件 → "."</summary>
    [Fact]
    public void Boundary_AsUnix_BackslashIsLiteral()
    {
        CliResult r = Run(null, "dirname", @"C:\a\b.txt", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
    }

    /// <summary>--as windows 强制反斜杠输出</summary>
    [Fact]
    public void Boundary_AsWindows_OutputBackslash()
    {
        CliResult r = Run(null, "dirname", "a/b/c", "--as", "windows");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a\\b\n", r.StdOut);
    }

    // ---- 退出码边界 ----

    /// <summary>空路径 → invalid_path → 退出码 3</summary>
    [Fact]
    public void Empty_InvalidPath_HumanTrack()
    {
        CliResult r = Run(null, "dirname", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("path is empty", r.StdErr);
    }

    /// <summary>空路径 JSON 轨：失败 envelope</summary>
    [Fact]
    public void Empty_InvalidPath_JsonGolden()
    {
        CliResult r = Run(null, "dirname", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path is empty"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>非批处理传 --read0 → 退出码 2</summary>
    [Fact]
    public void Read0_NonBatch_UsageError()
    {
        CliResult r = Run(null, "dirname", "a/b", "--read0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0 仅在 stdin 批处理", r.StdErr);
    }

    /// <summary>--as 非法值 → 解析错误 → 退出码 2，并列出可选值（§2.7 退出码表）</summary>
    [Fact]
    public void AsInvalidValue_UsageError()
    {
        CliResult r = Run(null, "dirname", "--as", "bogus", "a/b");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("'auto'", r.StdErr);
        Assert.Contains("'unix'", r.StdErr);
    }

    /// <summary>-0 与 --json 互斥 → 退出码 2</summary>
    [Fact]
    public void ZeroWithJson_UsageError()
    {
        CliResult r = Run(null, "dirname", "a/b", "--json", "-0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    // ---- 输出形态 ----

    /// <summary>-0：结果以 NUL 结尾</summary>
    [Fact]
    public void ZeroFlag_NulTerminated()
    {
        CliResult r = Run(null, "dirname", "a/b/c", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\0", r.StdOut);
    }

    /// <summary>stdin 批处理 JSONL 轨</summary>
    [Fact]
    public void StdinBatch_Jsonl()
    {
        CliResult r = Run("a/b\nc/d\n", "dirname", "-", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            """{"input":"a/b","dirname":"a"}""" + "\n" +
            """{"input":"c/d","dirname":"c"}""" + "\n",
            r.StdOut);
    }

    /// <summary>stdin 批处理某行失败：错误写 stderr 并继续，退出码取最大值</summary>
    [Fact]
    public void StdinBatch_EmptyLine_ContinuesWithExitThree()
    {
        CliResult r = Run("a/b\n\nc/d\n", "dirname", "-");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a\nc\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    /// <summary>--read0 搭配 stdin 批处理</summary>
    [Fact]
    public void StdinBatch_Read0()
    {
        CliResult r = Run("a/b\0c/d\0", "dirname", "-", "--read0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a\nc\n", r.StdOut);
    }

    // ---- --help ----

    [Fact]
    public void Help_KeepsExamplesAndBusinessResult()
    {
        CliResult r = Run(null, "dirname", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx dirname a/b/c.txt", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }
}
